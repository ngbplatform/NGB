using FluentAssertions;
using Moq;
using NGB.Attachments;
using NGB.Communications.Delivery;
using NGB.Contracts.BusinessObjects;
using NGB.Persistence.Attachments;
using NGB.Persistence.Communications;
using Xunit;

namespace NGB.Runtime.Tests.Communications;

public sealed class CommunicationRepositoryCompatibilityTests
{
    [Fact]
    public async Task Single_file_adapter_locks_unique_ids_in_order_and_excludes_unrelated_rows()
    {
        using var cancellation = new CancellationTokenSource();
        var ct = cancellation.Token;
        var target = new BusinessObjectRef(BusinessObjectKind.Document, "invoice", Guid.NewGuid());
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).Order().ToArray();
        Guid[] requested = [ids[2], ids[1], ids[0], ids[1]];
        var now = DateTime.UtcNow;
        var file = new AttachmentRecord(ids[1], target, "invoice.txt", "text/plain", 1, "sealed", "upload",
            AttachmentStatus.Ready, now, Guid.NewGuid(), now.AddHours(1), now);
        var foreign = file with { Id = ids[0], Target = target with { Id = Guid.NewGuid() } };
        var repository = new Mock<IAttachmentRepository>(MockBehavior.Strict);
        repository.Setup(x => x.GetByIdsAsync(target, requested, true, ct)).CallBase();
        var sequence = new MockSequence();
        repository.InSequence(sequence).Setup(x => x.GetAsync(ids[0], true, ct)).ReturnsAsync(foreign);
        repository.InSequence(sequence).Setup(x => x.GetAsync(ids[1], true, ct)).ReturnsAsync(file);
        repository.InSequence(sequence).Setup(x => x.GetAsync(ids[2], true, ct)).ReturnsAsync((AttachmentRecord?)null);

        var result = await repository.Object.GetByIdsAsync(target, requested, true, ct);

        result.Should().ContainSingle().Which.Value.Should().Be(file);
        repository.Verify(x => x.GetAsync(It.IsAny<Guid>(), true, ct), Times.Exactly(3));
    }

    [Fact]
    public async Task Existing_settings_adapter_reads_once_and_preserves_explicit_opt_out()
    {
        using var cancellation = new CancellationTokenSource();
        var ct = cancellation.Token;
        var users = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var channels = new[] { NotificationDeliveryChannel.Email };
        var optOut = new DeliverySetting(users[0], "notice", channels[0], false, 2);
        var repository = new Mock<IDeliveryPreferenceRepository>(MockBehavior.Strict);
        repository.Setup(x => x.ReadForNotificationAsync(users, optOut.Code, channels, ct)).CallBase();
        repository.Setup(x => x.ReadAsync(users, ct)).ReturnsAsync(
        [
            optOut,
            optOut with { Code = "other", Enabled = true },
            optOut with { Channel = NotificationDeliveryChannel.Sms, Enabled = true }
        ]);

        var result = await repository.Object.ReadForNotificationAsync(users, optOut.Code, channels, ct);

        result.Should().ContainSingle().Which.Should().Be(optOut);
        repository.Verify(x => x.ReadAsync(users, ct), Times.Once);
    }
}
