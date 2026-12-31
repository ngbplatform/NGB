using FluentAssertions;
using Moq;
using NGB.Application.Abstractions.Services;
using NGB.Communications.Delivery;
using NGB.Communications.Destinations;
using NGB.Communications.Messages;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.Communications;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.Runtime.Tests.Communications;

public sealed class QueueValidationTests
{
    private static readonly CommunicationContent Body = new("notice", "notice", "1", "Update", "Hello", "<p>Hello</p>");
    private static readonly CommunicationTarget Target = new(RecipientKind.System, null, "first", "first@example.org", "First", Body);
    private static readonly CommunicationCommand Command = new(CommunicationSource.PlatformJob, "job", "jobs",
        "event", NotificationDeliveryChannel.Email, [Target]);

    private readonly Mock<ICommunicationRepository> _repository = new();
    private readonly Mock<ICommunicationOutbox> _outbox = new();

    private CommunicationQueue Create()
    {
        _repository.Setup(x => x.ReserveAsync(It.IsAny<CommunicationOperation>(), default)).ReturnsAsync(true);
        var providers = new CommunicationProviders([
            new CommunicationProvider(NotificationDeliveryChannel.Email, "mail", "owner@example.org"),
            new CommunicationProvider(NotificationDeliveryChannel.Sms, "sms", "mobile")
        ]);
        return new CommunicationQueue(Mock.Of<IUnitOfWork>(x => x.HasActiveTransaction),
            _repository.Object, _outbox.Object, providers, TimeProvider.System);
    }

    [Fact]
    public async Task Invalid_requests_and_duplicate_destinations_never_publish_an_event()
    {
        var queue = Create();
        foreach (var command in new[]
        {
            Command with { Targets = [] },
            Command with { RequestKey = "key\n" },
            Command with { Targets = [Target, Target] },
            Command with { Targets = [Target with { Key = "" }] },
            Command with { Targets = [Target with { Name = "name\r" }] },
            Command with { Targets = [Target with { Address = "invalid" }] }
        })
        {
            await Assert.ThrowsAsync<NgbArgumentInvalidException>(() => queue.EnqueueAsync(command, default));
        }

        _outbox.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Content_limits_are_enforced_in_bytes_before_persisting_snapshots()
    {
        var queue = Create();
        foreach (var content in new[]
        {
            Body with { Text = " " },
            Body with { Subject = "line\rbreak" },
            Body with { Subject = new string('é', CommunicationMessageLimits.MaxSubjectBytes) },
            Body with { Text = new string('x', CommunicationMessageLimits.MaxTextBytes + 1) },
            Body with { Html = new string('x', CommunicationMessageLimits.MaxHtmlBytes + 1) },
            Body with { Subject = "" },
            Body with { Html = null },
            Body with { Metadata = new Dictionary<string, string> { ["key"] = new string('x', CommunicationMessageLimits.MaxMetadataBytes) } }
        })
        {
            var command = Command with { Targets = [Target with { Content = content }] };
            await Assert.ThrowsAsync<NgbArgumentInvalidException>(() => queue.EnqueueAsync(command, default));
        }

        _repository.Verify(x => x.AppendAsync(It.IsAny<CommunicationOperation>(), It.IsAny<IReadOnlyList<CommunicationSnapshot>>(),
            It.IsAny<IReadOnlyList<DeliveryRequest>>(), default), Times.Never);
        _outbox.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Each_snapshot_batch_includes_all_and_only_its_recipients()
    {
        var queue = Create();
        var targets = Enumerable.Range(0, 202).Select(i => Target with
        {
            Key = $"recipient-{i}",
            Address = $"recipient-{i}@example.org",
            Content = Body with { Text = $"group-{i % 101}" }
        }).ToArray();
        var saved = new List<Guid>();
        _repository.Setup(x => x.AppendAsync(It.IsAny<CommunicationOperation>(), It.IsAny<IReadOnlyList<CommunicationSnapshot>>(),
                It.IsAny<IReadOnlyList<DeliveryRequest>>(), default))
            .Callback<CommunicationOperation, IReadOnlyList<CommunicationSnapshot>, IReadOnlyList<DeliveryRequest>, CancellationToken>(
                (_, messages, deliveries, _) =>
                {
                    messages.Count.Should().BeInRange(1, 100);
                    deliveries.Select(x => x.CommunicationId).Should().BeEquivalentTo(messages.SelectMany(x => new[] { x.Id, x.Id }));
                    saved.AddRange(deliveries.Select(x => x.Id));
                })
            .Returns(Task.CompletedTask);

        var receipt = await queue.EnqueueAsync(Command with { Targets = targets }, default);

        saved.Should().HaveCount(202).And.OnlyHaveUniqueItems();
        receipt.DeliveryIds.Should().BeEquivalentTo(saved);
        _repository.Invocations.Count(x => x.Method.Name == nameof(ICommunicationRepository.AppendAsync)).Should().Be(2);
    }

    [Fact]
    public async Task Notification_sources_and_recipient_ownership_are_validated_before_reservation()
    {
        var queue = new NotificationQueue(Create());
        var recipient = new CommunicationRecipient("user", "+12025550101", Guid.NewGuid());
        var request = new EnqueueCommunicationRequest(CommunicationOrigin.WorkCenter, "event", "one",
            NotificationDeliveryChannel.Sms, [recipient], "", "Hello");
        foreach (var invalid in new[]
        {
            request with { SourceKey = "" },
            request with { SourceKey = new string('a', 513) },
            request with { SourceKey = new string('a', 201) },
            request with { EventKey = "" },
            request with { Recipients = null! },
            request with { Recipients = [] },
            request with { Recipients = new CommunicationRecipient[CommunicationMessageLimits.MaxRecipients + 1] },
            request with { Subject = null! },
            request with { Text = " " },
            request with { Origin = (CommunicationOrigin)99 },
            request with { Origin = CommunicationOrigin.PlatformJob },
            request with { Recipients = [null!] },
            request with { Recipients = [recipient with { UserId = Guid.Empty }] },
            request with { Recipients = [recipient with { UserId = null }] }
        })
        {
            await Assert.ThrowsAsync<NgbArgumentInvalidException>(() => queue.EnqueueAsync(invalid, default));
        }

        _repository.VerifyNoOtherCalls();
        await Assert.ThrowsAsync<NgbArgumentInvalidException>(() => queue.EnqueueAsync(
            request with { Channel = NotificationDeliveryChannel.InApp }, default));
        var queued = await queue.EnqueueAsync(request, default);
        queued.DeliveryIds.Should().ContainSingle();
    }

    [Fact]
    public void Channel_profiles_reject_unknown_input_types_and_unbounded_private_destinations()
    {
        CommunicationAddress.IsHeader(null).Should().BeTrue();
        var profile = new ExternalChannelAttribute(typeof(IPushNotificationSender));
        profile.IsValidAddress(" ").Should().BeFalse();
        profile.IsValidAddress(new string('x', 2049)).Should().BeFalse();
        profile.IsValidAddress("device\n").Should().BeFalse();
        var unknown = new ExternalChannelAttribute(typeof(IPushNotificationSender)) { AddressInputType = "custom" };
        unknown.IsValidAddress("value").Should().BeFalse();
        var text = new ExternalChannelAttribute(typeof(IPushNotificationSender)) { AddressInputType = "text" };
        text.IsValidAddress("valid").Should().BeTrue();
    }
}
