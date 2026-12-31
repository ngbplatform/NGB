using FluentAssertions;
using Moq;
using NGB.Communications.Delivery;
using NGB.Contracts.Communications;
using NGB.Core.Documents;
using NGB.Persistence.Communications;
using NGB.Runtime.Communications;
using NGB.Runtime.Security;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.Runtime.Tests.Communications;

public sealed partial class CommunicationAccessTests
{
    [Fact]
    public async Task Manual_delivery_can_be_resent_when_both_scenario_and_actor_allow_custom_addresses()
    {
        var composer = CreateComposer(Operator(Guid.NewGuid(), false));
        var row = Delivery("manual", []);

        var details = await composer.History.DetailsAsync(row.Id, default);
        var capabilities = await composer.Messages.CapabilitiesAsync(Order, default);

        details.CanResend.Should().BeTrue();
        capabilities.Scenarios.Should().ContainSingle().Which.CustomRecipient.Should().BeTrue();
    }

    [Theory]
    [InlineData("retired")]
    [InlineData("manual")]
    [InlineData("provider")]
    [InlineData("files")]
    [InlineData("missing")]
    [InlineData("channel")]
    public async Task Delivery_details_preserve_privacy_and_recheck_resend_requirements(string reason)
    {
        var actor = Operator(Guid.NewGuid(), reason != "files");
        var composer = CreateComposer(actor, custom: reason != "manual", enabled: reason != "provider");
        var file = Snapshot();
        if (reason == "files")
            file = file with { AttachmentId = file.Id, SnapshotId = null };
        if (reason == "missing")
        {
            _references.Document = null;
            _documents.Setup(x => x.GetAsync(Order.Id, default)).ReturnsAsync((DocumentRecord?)null);
        }

        var row = Delivery(reason, [file]);

        var details = await composer.History.DetailsAsync(row.Id, default);

        if (reason == "channel")
        {
            details.Item.Address.Should().BeNull();
            details.Item.Sender.Should().BeNull();
        }
        else
        {
            details.CanResend.Should().BeFalse();
            details.Files.Should().HaveCount(reason is "retired" or "files" ? 0 : 1);
        }
    }

    [Theory]
    [InlineData("source")]
    [InlineData("target")]
    [InlineData("processing")]
    [InlineData("channel")]
    [InlineData("count")]
    [InlineData("provider")]
    [InlineData("permission")]
    [InlineData("allowed")]
    public async Task Resend_preview_revalidates_the_original_delivery_and_its_files(string reason)
    {
        var composer = CreateComposer(Operator(Guid.NewGuid(), reason != "permission"), attachments: reason != "provider");
        var file = Snapshot() with { AttachmentId = Guid.NewGuid(), SnapshotId = null };
        var row = Delivery(reason, [file]);

        var preview = () => composer.Messages.PreviewAsync(null, row.Id, default);

        if (reason == "allowed")
            (await preview()).Files.Should().ContainSingle().Which.Should().Be(file);
        else if (reason == "permission")
            await preview.Should().ThrowAsync<NgbPermissionDeniedException>();
        else
            await preview.Should().ThrowAsync<CommunicationConflictException>();
    }

    [Theory]
    [InlineData("0")]
    [InlineData("9999")]
    [InlineData(" Accepted ")]
    public async Task Filters_require_a_canonical_enum_name(string status)
    {
        var history = CreateComposer(Operator()).History;

        var search = () => history.SearchAsync(new HistorySearchDto(Status: status), default);

        await search.Should().ThrowAsync<NgbArgumentInvalidException>();
        _records.VerifyNoOtherCalls();
    }

    private HistoryRecord Delivery(string reason, IReadOnlyList<CommunicationBinding> files)
    {
        var row = new HistoryRecord
        {
            Id = Guid.NewGuid(),
            CommunicationId = Guid.NewGuid(),
            ObjectId = reason == "target" ? null : Order.Id,
            ObjectKind = (short)Order.Kind,
            TypeCode = Order.TypeCode,
            Source = (short)(reason == "source" ? CommunicationSource.WorkCenter : CommunicationSource.BusinessObject),
            Status = (short)(reason == "processing" ? DeliveryStatus.Processing : DeliveryStatus.Accepted),
            Definition = reason == "retired" ? "retired" : Request.Definition,
            Channel = (short)(reason == "channel" ? NotificationDeliveryChannel.InApp : NotificationDeliveryChannel.Email),
            Template = "template",
            TemplateVersion = "1",
            Provider = "example",
            RecipientId = reason == "manual" ? null : Contact.Id,
            Address = Contact.Address!,
            Subject = "Title",
            Body = "Message",
            Sender = "sender@example.test",
            Attachments = reason == "count" ? files.Count + 1 : files.Count
        };
        _records.Setup(x => x.ReadAsync(It.Is<DeliveryHistoryQuery>(q => q.DeliveryId == row.Id), default))
            .ReturnsAsync([row]);
        _records.Setup(x => x.FilesAsync(row.CommunicationId, false, default)).ReturnsAsync(files);

        return row;
    }
}
