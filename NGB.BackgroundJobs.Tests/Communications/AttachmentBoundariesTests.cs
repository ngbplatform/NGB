using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NGB.Attachments;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Communications.Messages;
using NGB.Communications.Providers;
using NGB.Communications.Storage;
using NGB.Persistence.Communications;
using NGB.Runtime.Communications;

namespace NGB.BackgroundJobs.Tests.Communications;

public sealed class AttachmentBoundariesTests
{
    private const int Limit = 15 * 1024 * 1024;

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(1, Limit - 1, true)]
    [InlineData(1, Limit, true)]
    [InlineData(1, Limit + 1, false)]
    [InlineData(10, Limit - 1, true)]
    [InlineData(10, Limit, true)]
    [InlineData(10, Limit + 1, false)]
    [InlineData(11, 11, false)]
    public async Task Combined_budget_is_checked_before_storage_or_delivery(int count, int total, bool allowed)
    {
        var storage = new Store();
        var claim = Claim(count, total);
        var result = await RunAsync(claim, storage);
        result.Status.Should().Be(allowed ? DeliveryStatus.Accepted : DeliveryStatus.Failed);
        storage.Marked.Should().Be(allowed ? 1 : 0);
        storage.Sent.Should().Be(allowed ? 1 : 0);
        storage.Opened.Should().HaveCount(allowed ? count : 0);
        storage.Opened.Should().NotContain(stream => stream.CanRead);
        storage.Bytes.Should().Be(allowed ? total : 0);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(long.MaxValue)]
    public async Task Invalid_lengths_are_rejected_before_opening_any_file(long length)
    {
        var storage = new Store();
        var claim = Claim(2, 2);
        claim.Files = [claim.Files[0], claim.Files[1] with { SizeBytes = length }];

        var result = await RunAsync(claim, storage);

        result.Status.Should().Be(DeliveryStatus.Failed);
        result.ReasonCode.Should().Be(DeliveryReasonCodes.AttachmentLimit);
        storage.Opened.Should().BeEmpty();
        storage.Marked.Should().Be(0);
        storage.Sent.Should().Be(0);
    }

    [Theory]
    [InlineData("missing-snapshot", DeliveryStatus.Failed)]
    [InlineData("invalid-snapshot", DeliveryStatus.Failed)]
    [InlineData("storage-unavailable", DeliveryStatus.RetryScheduled)]
    [InlineData("missing", DeliveryStatus.Failed)]
    [InlineData("invalid-data", DeliveryStatus.Failed)]
    [InlineData("truncated", DeliveryStatus.Failed)]
    [InlineData("unavailable", DeliveryStatus.RetryScheduled)]
    [InlineData("corrupt", DeliveryStatus.Failed)]
    [InlineData("short", DeliveryStatus.Failed)]
    public async Task Partial_read_failure_closes_previous_inputs(string error, DeliveryStatus expected)
    {
        var storage = new Store { Failure = error };
        var result = await RunAsync(Claim(3, 512), storage);
        result.Status.Should().Be(expected);
        result.ReasonCode.Should().Be(expected == DeliveryStatus.Failed
            ? DeliveryReasonCodes.InvalidSnapshot
            : DeliveryReasonCodes.AttachmentUnavailable);
        result.CountAttempt.Should().BeFalse();
        storage.Opened.Should().NotBeEmpty().And.OnlyContain(stream => !stream.CanRead);
        storage.Sent.Should().Be(0);
        storage.Marked.Should().Be(0);
    }

    [Fact]
    public async Task Cancellation_during_a_failed_read_does_not_finalize_the_delivery()
    {
        using var cancellation = new CancellationTokenSource();
        var storage = new Store { Failure = "missing-snapshot", BeforeFailure = cancellation.Cancel };
        var send = () => RunAsync(Claim(3, 512), storage, cancellation.Token);

        var error = await send.Should().ThrowAsync<OperationCanceledException>();
        error.Which.CancellationToken.Should().Be(cancellation.Token);
        storage.Opened.Should().ContainSingle().Which.CanRead.Should().BeFalse();
        storage.Sent.Should().Be(0);
        storage.Marked.Should().Be(0);
    }

    [Fact]
    public async Task Retry_opens_new_streams_and_keeps_the_message_identity()
    {
        var storage = new Store { Retry = true };
        var claim = Claim(10, Limit);
        (await RunAsync(claim, storage)).Status.Should().Be(DeliveryStatus.RetryScheduled);
        storage.Opened.Should().HaveCount(10).And.OnlyContain(stream => !stream.CanRead);
        (await RunAsync(claim, storage)).Status.Should().Be(DeliveryStatus.Accepted);
        storage.Opened.Should().HaveCount(20).And.OnlyHaveUniqueItems().And.OnlyContain(stream => !stream.CanRead);
        storage.MessageIds.Should().HaveCount(2).And.OnlyContain(value => value == storage.MessageIds[0]);
        storage.Bytes.Should().Be(2 * Limit);
    }

    private static DeliveryClaim Claim(int count, int total)
    {
        var files = Enumerable.Range(0, count).Select(index =>
        {
            var length = index == 0 ? total - count + 1 : 1;
            var hash = Convert.ToHexStringLower(SHA256.HashData(new byte[length]));
            return new DeliveryFile(index.ToString(), index % 2 == 1, $"file-{index}.bin", "application/octet-stream", length, hash);
        }).ToArray();
        return new DeliveryClaim
        {
            Id = Guid.CreateVersion7(),
            EventId = Guid.CreateVersion7(),
            ValidEvent = true,
            SenderKey = "sender@example.test",
            Address = "recipient@example.test",
            Subject = "Report",
            BodyText = "Text",
            BodyHtml = "<p>Text</p>",
            Files = files
        };
    }

    private static async Task<DeliveryResult> RunAsync(DeliveryClaim claim, Store store, CancellationToken ct = default)
    {
        await using var services = new ServiceCollection()
            .AddSingleton<ICommunicationSnapshotStorage>(store)
            .AddSingleton<ISealedAttachmentReader>(store)
            .AddSingleton<IEmailSender>(store)
            .BuildServiceProvider();
        var clock = TimeProvider.System;
        var dispatch = new CommunicationDispatch(services, new DeliveryPolicy(clock, new Random(1)), clock);
        return await dispatch.SendAsync(claim, NotificationDeliveryChannel.Email, new DeliveryOptions(), _ =>
        {
            store.Marked++;
            return Task.FromResult(true);
        }, ct);
    }

    private sealed class Store : ICommunicationSnapshotStorage, ISealedAttachmentReader, IEmailSender
    {
        public int Marked { get; set; }
        public int Sent { get; private set; }
        public long Bytes { get; private set; }
        public bool Retry { get; init; }
        public string? Failure { get; init; }
        public Action? BeforeFailure { get; init; }
        public List<MemoryStream> Opened { get; } = [];
        public List<string> MessageIds { get; } = [];

        public Task WriteAsync(string key, Stream source, long length, CancellationToken ct) => throw new NotSupportedException();

        public Task DeleteAsync(string key, CancellationToken ct) => throw new NotSupportedException();

        public Task<Stream> OpenReadAsync(string key, long length, CancellationToken ct)
        {
            if (key == "1" && Failure is not null)
            {
                BeforeFailure?.Invoke();

                switch (Failure)
                {
                    case "missing-snapshot":
                        throw new CommunicationSnapshotNotFoundException();
                    case "invalid-snapshot":
                        throw new InvalidCommunicationSnapshotException();
                    case "storage-unavailable":
                        throw new AttachmentStorageUnavailableException();
                    case "missing":
                        throw new FileNotFoundException();
                    case "invalid-data":
                        throw new InvalidDataException();
                    case "truncated":
                        throw new EndOfStreamException();
                    case "unavailable":
                        throw new IOException();
                }
            }

            var bytes = new byte[key == "1" && Failure == "short" ? 0 : length];
            if (key == "1" && Failure == "corrupt")
                bytes[0] = 1;

            var source = new MemoryStream(bytes);
            Opened.Add(source);
            return Task.FromResult<Stream>(source);
        }

        public async Task<CommunicationAttempt> SendAsync(EmailMessage message, CancellationToken ct)
        {
            Sent++;
            MessageIds.Add(message.MessageId);
            foreach (var attachment in message.Attachments)
            {
                var source = await attachment.OpenReadAsync(ct);
                await source.CopyToAsync(Stream.Null, ct);
                Bytes += source.Position;
            }

            return Retry && Sent == 1
                ? new CommunicationAttempt(AttemptOutcome.TemporaryFailure, "smtp_temporary")
                : new CommunicationAttempt(AttemptOutcome.Accepted, "accepted");
        }
    }
}
