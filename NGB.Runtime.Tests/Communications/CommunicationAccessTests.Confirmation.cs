using FluentAssertions;
using Moq;
using NGB.Contracts.Communications;
using NGB.Persistence.Communications;
using NGB.Runtime.Communications;
using NGB.Runtime.Security;
using Xunit;

namespace NGB.Runtime.Tests.Communications;

public sealed partial class CommunicationAccessTests
{
    private async Task<CommunicationService.PendingSend> PendingAsync(CommunicationService service, PermissionSnapshot actor)
    {
        var file = Snapshot();
        _records.Setup(x => x.FileAsync(file.Id, It.IsAny<bool>(), default)).ReturnsAsync(
            new StoredCommunicationFile(file, Order, CommunicationAccess.Actor(actor), (short)CommunicationFileState.Ready, null));
        var prepared = await service.PrepareAsync(Request, default);
        var edit = new RecipientEditDto(null, "Guest", "Guest@example.test", "Title", "Message");
        var request = new PreviewCommunicationDto(Request, prepared.Version, [edit], [], file.Id);
        var (preview, _) = await service.PreviewAsync(request, null, default);
        var command = new CommunicationService.Confirmation(request, null, Guid.NewGuid(), preview.Confirmation);

        var (receipt, pending) = await service.PrepareSendAsync(command, default);

        receipt.Should().BeNull();
        pending.Should().NotBeNull();
        return pending!;
    }

    [Theory]
    [InlineData("actor")]
    [InlineData("bootstrap")]
    [InlineData("identity")]
    [InlineData("unlinked-after-preview")]
    [InlineData("version")]
    [InlineData("unlinked")]
    [InlineData("lock")]
    public async Task Confirmation_rechecks_identity_permissions_and_actor_lock(string reason)
    {
        var actor = Operator(reason == "unlinked" ? null : Guid.NewGuid(), false);
        var service = CreateComposer(actor).Messages;
        var pending = await PendingAsync(service, actor);
        var changed = reason switch
        {
            "actor" => pending with { ActorKey = "other" },
            "bootstrap" => pending with { BootstrapAdmin = true },
            "identity" => pending with { UserId = Guid.NewGuid() },
            "unlinked-after-preview" => pending with { UserId = null },
            "version" => pending with { AccessVersion = 2 },
            _ => pending
        };

        var confirm = () => service.CompleteSendAsync(changed, default);

        await confirm.Should().ThrowAsync<NgbPermissionDeniedException>();
        _operations.Verify(x => x.ReserveAsync(It.IsAny<CommunicationOperation>(), default), Times.Never);
        _operations.Verify(x => x.LockActorAsync(actor.AuthSubject!, actor.UserId, actor.AccessVersion, default),
            reason == "lock" ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task A_changed_attachment_under_the_document_lock_invalidates_the_confirmation()
    {
        var actor = Operator();
        var service = CreateComposer(actor).Messages;
        var pending = await PendingAsync(service, actor);
        var changed = Snapshot();
        var id = pending.Files.Single().Id;
        _records.Setup(x => x.FileAsync(id, true, default)).ReturnsAsync(
            new StoredCommunicationFile(changed with { Id = id, SnapshotId = id, FileName = "replacement.xlsx" },
                Order, pending.ActorKey, (short)CommunicationFileState.Ready, null));

        var confirm = () => service.CompleteSendAsync(pending, default);

        await confirm.Should().ThrowAsync<CommunicationConflictException>();
        _operations.Verify(x => x.ReserveAsync(It.IsAny<CommunicationOperation>(), default), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Replayed_request_ids_must_match_the_original_confirmation_in_both_phases(bool same)
    {
        var actor = Operator();
        var service = CreateComposer(actor).Messages;
        var pending = await PendingAsync(service, actor);
        var prior = new CommunicationReceipt(Guid.NewGuid(), same ? pending.Fingerprint : "changed", [Guid.NewGuid()]);
        _operations.Setup(x => x.FindAsync(pending.ActorKey, CommunicationSource.BusinessObject,
            pending.Command.RequestId.ToString("N"), default)).ReturnsAsync(prior);

        var prepare = () => service.PrepareSendAsync(pending.Command, default);
        var confirm = () => service.CompleteSendAsync(pending, default);

        if (same)
        {
            (await prepare()).Receipt!.DeliveryIds.Should().Equal(prior.DeliveryIds);
            (await confirm()).DeliveryIds.Should().Equal(prior.DeliveryIds);
        }
        else
        {
            await prepare.Should().ThrowAsync<CommunicationConflictException>();
            await confirm.Should().ThrowAsync<CommunicationConflictException>();
        }

        _operations.Verify(x => x.ReserveAsync(It.IsAny<CommunicationOperation>(), default), Times.Never);
    }

    [Fact]
    public async Task Replaying_a_resend_requires_the_original_record_to_identify_a_target()
    {
        var actor = Operator();
        var service = CreateComposer(actor).Messages;
        var row = Delivery("target", []);
        var command = new CommunicationService.Confirmation(null, row.Id, Guid.NewGuid(), new string('a', 64));
        var fingerprint = CommunicationQueue.Digest(new
        {
            request = command.Request,
            original = command.Original,
            confirmation = command.ConfirmationToken
        });
        _operations.Setup(x => x.FindAsync(CommunicationAccess.Actor(actor), CommunicationSource.BusinessObject,
                command.RequestId.ToString("N"), default))
            .ReturnsAsync(new CommunicationReceipt(Guid.NewGuid(), fingerprint, [row.Id]));

        var confirm = () => service.PrepareSendAsync(command, default);

        await confirm.Should().ThrowAsync<CommunicationNotFoundException>();
    }

    [Fact]
    public async Task Confirmed_custom_destinations_are_queued_as_manual_recipients()
    {
        var actor = Operator();
        var service = CreateComposer(actor).Messages;
        var pending = await PendingAsync(service, actor);
        _operations.Setup(x => x.LockActorAsync(actor.AuthSubject!, null, actor.AccessVersion, default)).ReturnsAsync(true);
        _operations.Setup(x => x.ReserveAsync(It.IsAny<CommunicationOperation>(), default)).ReturnsAsync(true);

        var receipt = await service.CompleteSendAsync(pending, default);

        receipt.DeliveryIds.Should().ContainSingle();
        _operations.Verify(x => x.AppendAsync(It.IsAny<CommunicationOperation>(), It.IsAny<IReadOnlyList<CommunicationSnapshot>>(),
            It.Is<IReadOnlyList<DeliveryRequest>>(items => items.Count == 1
                && items[0].RecipientKind == RecipientKind.Manual && items[0].RecipientId == null
                && items[0].Address == "Guest@example.test"), default), Times.Once);
    }
}
