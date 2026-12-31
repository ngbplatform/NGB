using System.Text.Json;
using FluentAssertions;
using Moq;
using NGB.Attachments;
using NGB.Communications.Configuration;
using NGB.Communications.Storage;
using NGB.Contracts.Communications;
using NGB.Persistence.Communications;
using NGB.Runtime.Communications;
using NGB.Runtime.Security;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.Runtime.Tests.Communications;

public sealed partial class CommunicationAccessTests
{
    private static CommunicationBinding Snapshot(long version = 1)
    {
        var id = Guid.NewGuid();
        var binding = JsonSerializer.Serialize(new { Request, Version = version });
        return new CommunicationBinding(id, null, id, "snapshot", "file.xlsx", "application/octet-stream", 1, binding, null);
    }

    [Fact]
    public void File_validation_enforces_safe_headers_paths_and_shared_size_and_count_limits()
    {
        var limits = new DeliveryOptions { MaxAttachments = 2, MaxAttachmentsSizeBytes = 2 };
        var files = CreateComposer(Operator(), limits: limits).Files;
        var file = Snapshot();
        files.Validate([file, file with { FileName = new string('x', 255) }]);

        Assert.Throws<NgbArgumentInvalidException>(() => files.Validate([file, file, file]));
        foreach (var invalid in new[]
        {
            file with { SizeBytes = -1 },
            file with { SizeBytes = 2 },
            file with { FileName = "bad\rname" },
            file with { FileName = "../file" },
            file with { FileName = "folder\\file" },
            file with { FileName = "" },
            file with { FileName = new string('x', 256) },
            file with { ContentType = "text/plain\nextra" }
        })
        {
            Assert.Throws<NgbArgumentInvalidException>(() => files.Validate([file, invalid]));
        }
    }

    [Theory]
    [InlineData("generator")]
    [InlineData("storage")]
    [InlineData("provider")]
    [InlineData("seek")]
    [InlineData("empty")]
    [InlineData("oversize")]
    public async Task Invalid_workbooks_are_never_registered(string reason)
    {
        var generator = new Mock<ICommunicationWorkbook>();
        generator.SetupGet(x => x.Code).Returns(Request.Definition);
        generator.Setup(x => x.GenerateAsync(Request, It.IsAny<Stream>(), default)).ReturnsAsync("order.xlsx");
        var composer = CreateComposer(Operator(), attachments: reason != "provider",
            workbook: reason == "generator" ? null : generator.Object,
            limits: new DeliveryOptions { MaxAttachmentsSizeBytes = 1 });
        using var stream = reason == "seek" ? Mock.Of<Stream>() : new MemoryStream(new byte[reason == "empty" ? 0 : 2]);

        var register = () => composer.Files.RegisterAsync(Request, stream, reason != "storage", default);

        await register.Should().ThrowAsync<NgbArgumentInvalidException>();
        _records.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Downloading_an_attachment_rechecks_read_permission(bool allowed)
    {
        var actor = Operator(Guid.NewGuid(), allowed);
        var composer = CreateComposer(actor);
        var file = Snapshot() with { SnapshotId = null, AttachmentId = Guid.NewGuid() };
        _records.Setup(x => x.FileAsync(file.Id, false, default)).ReturnsAsync(
            new StoredCommunicationFile(file, Order, CommunicationAccess.Actor(actor), (short)CommunicationFileState.Ready, null));

        var download = () => composer.Files.ResolveDownloadAsync(file.Id, default);

        if (allowed)
            (await download()).Should().Be(file);
        else
            await download.Should().ThrowAsync<NgbPermissionDeniedException>();
    }

    [Fact]
    public async Task Attachment_permission_is_required_before_loading_file_metadata()
    {
        var actor = Operator(Guid.NewGuid(), false);
        var composer = CreateComposer(actor);
        var context = await composer.Preparation.ResolveAsync(actor, Request, null, default);
        var preview = new PreviewCommunicationDto(Request, context.Fingerprint, [], [Guid.NewGuid()]);

        var resolve = () => composer.Files.ResolveAsync(actor, preview, context, false, default);

        await resolve.Should().ThrowAsync<NgbPermissionDeniedException>();
        _records.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("stale")]
    [InlineData("snapshot")]
    [InlineData("no-snapshot")]
    [InlineData("provider")]
    public async Task Generated_files_require_a_matching_snapshot_binding_and_provider(string reason)
    {
        var actor = Operator();
        var composer = CreateComposer(actor, attachments: reason != "provider");
        var file = Snapshot(reason == "stale" ? 2 : 1);
        if (reason == "empty")
            file = file with { Binding = "null" };
        if (reason == "no-snapshot")
            file = file with { SnapshotId = null };
        if (reason == "snapshot")
            file = file with { SnapshotId = Guid.NewGuid() };

        _records.Setup(x => x.FileAsync(file.Id, false, default)).ReturnsAsync(
            new StoredCommunicationFile(file, Order, CommunicationAccess.Actor(actor), (short)CommunicationFileState.Ready, null));
        var context = await composer.Preparation.ResolveAsync(actor, Request, null, default);
        var preview = new PreviewCommunicationDto(Request, context.Fingerprint, [], [], file.Id);
        var resolve = () => composer.Files.ResolveAsync(actor, preview, context, false, default);
        var download = () => composer.Files.ResolveDownloadAsync(file.Id, default);

        if (reason == "provider")
            await resolve.Should().ThrowAsync<NgbArgumentInvalidException>();
        else
            await resolve.Should().ThrowAsync<CommunicationConflictException>();

        if (reason == "empty")
            await download.Should().ThrowAsync<NgbArgumentInvalidException>();
        if (reason == "stale")
            await download.Should().ThrowAsync<CommunicationConflictException>();
    }

    [Fact]
    public async Task File_checks_open_each_source_and_dispose_the_verified_streams()
    {
        var snapshot = Snapshot();
        var attachment = Snapshot() with { SnapshotId = null, AttachmentId = Guid.NewGuid(), StorageKey = "sealed" };
        var snapshots = new Mock<ICommunicationSnapshotStorage>(MockBehavior.Strict);
        var reader = new Mock<ISealedAttachmentReader>(MockBehavior.Strict);
        var storage = new CommunicationStorage(snapshots.Object, reader.Object);
        using var source = new MemoryStream([1]);
        var generated = new MemoryStream([1]);
        var sealedFile = new MemoryStream([2]);
        snapshots.Setup(x => x.WriteAsync(snapshot.StorageKey, source, snapshot.SizeBytes, default))
            .Returns(Task.CompletedTask);
        snapshots.Setup(x => x.OpenReadAsync(snapshot.StorageKey, snapshot.SizeBytes, default))
            .ReturnsAsync(generated);
        reader.Setup(x => x.OpenReadAsync(attachment.StorageKey, attachment.SizeBytes, default))
            .ReturnsAsync(sealedFile);

        storage.CanWrite.Should().BeTrue();
        await storage.WriteAsync(snapshot, source, default);
        await storage.CheckAsync([snapshot, attachment], default);

        snapshots.VerifyAll();
        reader.VerifyAll();
        generated.CanRead.Should().BeFalse();
        sealedFile.CanRead.Should().BeFalse();
        source.CanRead.Should().BeTrue();
    }

    [Fact]
    public async Task Missing_corrupt_and_unavailable_snapshots_keep_distinct_errors()
    {
        var file = Snapshot();
        var snapshots = new Mock<ICommunicationSnapshotStorage>();
        var storage = new CommunicationStorage(snapshots.Object);

        await CheckAsync<CommunicationSnapshotNotFoundException>(new FileNotFoundException());
        await CheckAsync<InvalidCommunicationSnapshotException>(new InvalidDataException());
        await CheckAsync<InvalidCommunicationSnapshotException>(new EndOfStreamException());
        await CheckAsync<AttachmentStorageUnavailableException>(new IOException());

        async Task CheckAsync<TException>(Exception failure) where TException : Exception
        {
            snapshots.Setup(x => x.OpenReadAsync(file.StorageKey, file.SizeBytes, default))
                .ThrowsAsync(failure);

            await Assert.ThrowsAsync<TException>(() => storage.OpenVerifiedAsync(file, default));
        }
    }

    [Fact]
    public async Task Unexpected_verification_errors_preserve_the_original_exception_and_stack_after_cleanup()
    {
        var file = Snapshot();
        var failure = new InvalidOperationException("Cannot read stream length.");
        var stream = new Mock<Stream>();
        stream.SetupGet(x => x.CanSeek).Returns(true);
        stream.SetupGet(x => x.Length).Throws(failure);
        stream.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);
        var snapshots = new Mock<ICommunicationSnapshotStorage>();
        snapshots.Setup(x => x.OpenReadAsync(file.StorageKey, file.SizeBytes, default)).ReturnsAsync(stream.Object);
        var storage = new CommunicationStorage(snapshots.Object);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => storage.OpenVerifiedAsync(file, default));

        error.Should().BeSameAs(failure);
        error.StackTrace.Should().Contain(nameof(SnapshotIntegrity.MatchesAsync));
        stream.Verify(x => x.DisposeAsync(), Times.Once);
    }

    [Fact]
    public async Task Cancellation_during_disposal_of_an_invalid_snapshot_takes_precedence()
    {
        using var cancellation = new CancellationTokenSource();
        var file = Snapshot();
        var stream = new Mock<Stream>();
        stream.Setup(x => x.DisposeAsync()).Callback(cancellation.Cancel).Returns(ValueTask.CompletedTask);
        var snapshots = new Mock<ICommunicationSnapshotStorage>();
        snapshots.Setup(x => x.OpenReadAsync(file.StorageKey, file.SizeBytes, cancellation.Token))
            .ReturnsAsync(stream.Object);
        var storage = new CommunicationStorage(snapshots.Object);

        var error = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            storage.OpenVerifiedAsync(file, cancellation.Token));

        error.CancellationToken.Should().Be(cancellation.Token);
        stream.Verify(x => x.DisposeAsync(), Times.Once);
    }

    [Fact]
    public async Task Missing_storage_is_reported_for_each_file_source()
    {
        var storage = new CommunicationStorage();
        var file = Snapshot();
        await Assert.ThrowsAsync<NgbArgumentInvalidException>(() => storage.WriteAsync(file, Stream.Null, default));
        await Assert.ThrowsAsync<NgbArgumentInvalidException>(() => storage.OpenVerifiedAsync(file, default));
        await Assert.ThrowsAsync<NgbArgumentInvalidException>(() =>
            storage.OpenVerifiedAsync(file with { SnapshotId = null, AttachmentId = file.Id }, default));
    }
}
