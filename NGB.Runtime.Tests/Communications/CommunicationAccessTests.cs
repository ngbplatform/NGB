using FluentAssertions;
using Moq;
using NGB.Application.Abstractions.BusinessObjects;
using NGB.Application.Abstractions.Features;
using NGB.Application.Abstractions.Services;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Communications.Providers;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Common;
using NGB.Contracts.Communications;
using NGB.Contracts.Services;
using NGB.Core.Catalogs;
using NGB.Core.Documents;
using NGB.Core.Features;
using NGB.Core.Security;
using NGB.Definitions.Communications;
using NGB.Metadata.Catalogs.Storage;
using NGB.Metadata.Documents.Storage;
using NGB.Persistence.Attachments;
using NGB.Persistence.Catalogs;
using NGB.Persistence.Communications;
using NGB.Persistence.Documents;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.AuditLog;
using NGB.Runtime.Communications;
using NGB.Runtime.Security;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.Runtime.Tests.Communications;

public sealed partial class CommunicationAccessTests
{
    private static readonly BusinessObjectRef Catalog = new(BusinessObjectKind.CatalogItem, "example.party", Guid.NewGuid());
    private static readonly BusinessObjectRef Order = new(BusinessObjectKind.Document, "example.order", Guid.NewGuid());
    private static readonly PrepareCommunicationDto Request = new(Order, "case.abc", new(2026, 1, 1), new(2026, 1, 31));

    private readonly Mock<INgbAccessChecker> _access = new(MockBehavior.Strict);
    private readonly Mock<INgbFeatureService> _features = new(MockBehavior.Strict);
    private readonly Mock<IBusinessObjectResolver> _objects = new(MockBehavior.Strict);
    private readonly Mock<IDocumentRepository> _documents = new(MockBehavior.Strict);
    private readonly Mock<ICatalogRepository> _catalogs = new(MockBehavior.Strict);
    private readonly Mock<ICatalogService> _items = new(MockBehavior.Strict);

    [Theory]
    [InlineData(false, true, "user")]
    [InlineData(true, false, "user")]
    [InlineData(true, true, null)]
    [InlineData(true, true, " ")]
    public async Task Rejects_unauthenticated_inactive_or_unidentifiable_actors_even_with_admin_claims(
        bool authenticated, bool active, string? subject)
    {
        var actor = new PermissionSnapshot(null, subject, authenticated, active, true, 1, []);
        _features.Setup(x => x.RequireAsync(NgbFeatures.Communications, default)).Returns(Task.CompletedTask);
        _access.Setup(x => x.GetSnapshotAsync(default)).ReturnsAsync(actor);

        var load = () => Create().CurrentAsync(default);

        await load.Should().ThrowAsync<NgbPermissionDeniedException>();
        _objects.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Bootstrap_admin_without_a_platform_user_still_obeys_attachment_deployment_settings()
    {
        var actor = new PermissionSnapshot(null, "administrator", true, true, true, 0, []);
        _features.Setup(x => x.RequireAsync(NgbFeatures.Communications, default)).Returns(Task.CompletedTask);
        _features.SetupSequence(x => x.IsEnabledAsync(NgbFeatures.Attachments, default))
            .ReturnsAsync(false).ReturnsAsync(true);
        _access.Setup(x => x.GetSnapshotAsync(default)).ReturnsAsync(actor);
        var access = Create();

        (await access.CurrentAsync(default)).Should().BeSameAs(actor);
        (await access.CanAttachAsync(actor, default)).Should().BeFalse();
        (await access.CanAttachAsync(actor, default)).Should().BeTrue();
        (await access.CanAttachAsync(User(), default)).Should().BeFalse();

        var scope = CommunicationAccess.Scope(actor);
        scope.UserId.Should().BeNull();
        scope.AllTypes.Should().BeTrue();
        scope.ViewAll.Should().BeTrue();
        scope.ViewSystem.Should().BeTrue();
        scope.ActorKey.Should().NotContain("administrator");
    }

    [Fact]
    public async Task History_requires_both_view_permissions_and_separates_system_records_from_other_users()
    {
        var party = CommunicationAccess.Key(Catalog, NgbPermissionActions.ViewCommunications);
        var order = CommunicationAccess.Key(Order, NgbPermissionActions.ViewCommunications);
        var reader = User(NgbSystemPermissions.CommunicationsView, NgbSystemPermissions.CommunicationsViewAll,
            party, order, CommunicationAccess.Key(Order, NgbPermissionActions.View));

        var scope = CommunicationAccess.Scope(reader);
        scope.Documents.Should().Equal(Order.TypeCode);
        scope.Catalogs.Should().BeEmpty();
        scope.AllTypes.Should().BeFalse();
        scope.ViewAll.Should().BeTrue();
        scope.ViewSystem.Should().BeFalse();

        var restricted = User(NgbSystemPermissions.CommunicationsView, NgbSystemPermissions.CommunicationsViewSystem,
            party, CommunicationAccess.Key(Catalog, NgbPermissionActions.View));
        CommunicationAccess.Scope(restricted).Catalogs.Should().Equal(Catalog.TypeCode);
        CommunicationAccess.Scope(restricted).ViewAll.Should().BeFalse();
        var denied = () => Create().RequireHistoryObjectAsync(Order, restricted, default);
        await denied.Should().ThrowAsync<NgbPermissionDeniedException>();
        _objects.VerifyNoOtherCalls();
        var noGlobalPermission = () => CommunicationAccess.Scope(User(order));
        noGlobalPermission.Should().Throw<NgbPermissionDeniedException>();
    }

    [Theory]
    [InlineData(BusinessObjectKind.Document)]
    [InlineData(BusinessObjectKind.CatalogItem)]
    public async Task A_registered_type_offers_history_to_a_reader_even_without_send_permission(BusinessObjectKind kind)
    {
        var target = kind == BusinessObjectKind.Document ? Order : Catalog;
        var reader = User(NgbSystemPermissions.CommunicationsView,
            CommunicationAccess.Key(target, NgbPermissionActions.View),
            CommunicationAccess.Key(target, NgbPermissionActions.ViewCommunications));
        var repository = new Mock<ICommunicationHistoryRepository>(MockBehavior.Strict);
        _objects.Setup(x => x.ResolveAsync(target, default)).ReturnsAsync(new ResolvedBusinessObject(target, null));
        var service = CreateService(reader, repository.Object, target);

        var result = await service.CapabilitiesAsync(target, default);

        result.CanViewHistory.Should().BeTrue();
        result.Scenarios.Should().BeEmpty();
        _objects.Verify(x => x.ResolveAsync(target, default), Times.Once);
        repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task An_unregistered_type_requires_visible_history_for_the_exact_record(bool sameCode, bool visible)
    {
        var target = sameCode ? Catalog with { TypeCode = Order.TypeCode } : Order with { TypeCode = "example.other" };
        var reader = User(NgbSystemPermissions.CommunicationsView,
            CommunicationAccess.Key(target, NgbPermissionActions.View),
            CommunicationAccess.Key(target, NgbPermissionActions.ViewCommunications),
            CommunicationAccess.Key(target, NgbPermissionActions.SendCommunication));
        _objects.Setup(x => x.ResolveAsync(target, default)).ReturnsAsync(new ResolvedBusinessObject(target, null));
        var repository = new Mock<ICommunicationHistoryRepository>(MockBehavior.Strict);
        repository.Setup(x => x.HasVisibleHistoryAsync(
                It.Is<HistoryScope>(scope => scope.ActorKey == CommunicationAccess.Actor(reader)
                    && scope.UserId == reader.UserId && !scope.ViewAll && !scope.AllTypes), target, default))
            .ReturnsAsync(visible);
        var service = CreateService(reader, repository.Object, Order);

        var result = await service.CapabilitiesAsync(target, default);

        result.CanViewHistory.Should().Be(visible);
        result.Scenarios.Should().BeEmpty();
        repository.VerifyAll();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Missing_either_history_permission_prevents_the_delivery_lookup(bool global)
    {
        var reader = User(CommunicationAccess.Key(Catalog, NgbPermissionActions.View),
            global ? NgbSystemPermissions.CommunicationsView
                : CommunicationAccess.Key(Catalog, NgbPermissionActions.ViewCommunications));
        var repository = new Mock<ICommunicationHistoryRepository>(MockBehavior.Strict);
        var service = CreateService(reader, repository.Object, Order);

        var result = await service.CapabilitiesAsync(Catalog, default);

        result.CanViewHistory.Should().BeFalse();
        result.Scenarios.Should().BeEmpty();
        repository.VerifyNoOtherCalls();
        _objects.VerifyNoOtherCalls();
    }

    [Fact]
    public void Workbook_permissions_do_not_transfer_between_print_and_report_export()
    {
        const string report = "example.statement";
        var print = new CommunicationDefinition("order", "Order", Order.Kind, Order.TypeCode,
            NotificationDeliveryChannel.Email, typeof(CommunicationAccessTests), "valid.json", PrintDocument: true);
        var statement = print with { PrintDocument = false, ReportCode = report };
        var printPermission = CommunicationAccess.Key(Order, NgbPermissionActions.Print);
        var view = new NgbPermissionKey(NgbResourceKinds.Report, report, NgbPermissionActions.View);
        var execute = new NgbPermissionKey(NgbResourceKinds.Report, report, NgbPermissionActions.Execute);
        var export = new NgbPermissionKey(NgbResourceKinds.Report, report, NgbPermissionActions.Export);

        CommunicationAccess.CanReadFiles(User(printPermission), Order, print).Should().BeTrue();
        CommunicationAccess.CanReadFiles(User(view, execute, export), Order, print).Should().BeFalse();
        CommunicationAccess.CanReadFiles(User(printPermission), Order, print with { PrintDocument = false }).Should().BeFalse();
        CommunicationAccess.CanReadFiles(User(printPermission), Order, statement).Should().BeFalse();
        CommunicationAccess.CanReadFiles(User(view, export), Order, statement).Should().BeFalse();
        CommunicationAccess.CanReadFiles(User(view, execute), Order, statement).Should().BeFalse();
        CommunicationAccess.CanReadFiles(User(view, execute, export), Order, statement).Should().BeTrue();
    }

    [Theory]
    [InlineData("missing", false)]
    [InlineData("wrong-kind", true)]
    [InlineData("deleted", false)]
    [InlineData("marked", true)]
    [InlineData("active", false)]
    [InlineData("active", true)]
    public async Task Only_the_current_active_catalog_identity_can_be_confirmed(string state, bool locked)
    {
        var timestamp = DateTime.UnixEpoch.AddDays(12);
        var row = state == "missing" ? null : new CatalogRecord
        {
            Id = Catalog.Id,
            CatalogCode = state == "wrong-kind" ? "other" : Catalog.TypeCode,
            CreatedAtUtc = DateTime.UnixEpoch,
            UpdatedAtUtc = timestamp,
            IsDeleted = state == "deleted"
        };
        _objects.Setup(x => x.ResolveAsync(Catalog, default)).ReturnsAsync(new ResolvedBusinessObject(Catalog, null));
        if (locked)
            _catalogs.Setup(x => x.GetForUpdateAsync(Catalog.Id, default)).ReturnsAsync(row);
        else
            _catalogs.Setup(x => x.GetAsync(Catalog.Id, default)).ReturnsAsync(row);

        if (state is "active" or "marked")
        {
            _items.Setup(x => x.GetByIdAsync(Catalog.TypeCode, Catalog.Id, default))
                .ReturnsAsync(new CatalogItemDto(Catalog.Id, "Party", new RecordPayload(), state == "marked", false));
        }

        var version = await Create().VersionAsync(Catalog, locked, default);

        version.Should().Be(state == "active" ? timestamp.Ticks : null);
        _objects.Verify(x => x.ResolveAsync(Catalog, default), Times.Once);
    }

    [Theory]
    [InlineData("missing", false)]
    [InlineData("wrong-kind", true)]
    [InlineData("draft", true)]
    [InlineData("marked", false)]
    [InlineData("posted", false)]
    [InlineData("posted", true)]
    public async Task Confirmation_requires_the_same_posted_document_type(string state, bool locked)
    {
        var row = state == "missing" ? null : new DocumentRecord
        {
            Id = Order.Id,
            TypeCode = state == "wrong-kind" ? "other" : Order.TypeCode,
            DateUtc = DateTime.UnixEpoch,
            Status = state == "draft" ? DocumentStatus.Draft : DocumentStatus.Posted,
            MarkedForDeletionAtUtc = state == "marked" ? DateTime.UnixEpoch : null,
            Version = 12
        };
        _objects.Setup(x => x.ResolveAsync(Order, default)).ReturnsAsync(new ResolvedBusinessObject(Order, null));
        if (locked)
            _documents.Setup(x => x.GetForUpdateAsync(Order.Id, default)).ReturnsAsync(row);
        else
            _documents.Setup(x => x.GetAsync(Order.Id, default)).ReturnsAsync(row);

        var version = await Create().VersionAsync(Order, locked, default);

        version.Should().Be(state == "posted" ? 12L : null);
        _objects.Verify(x => x.ResolveAsync(Order, default), Times.Once);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    [InlineData(99, true)]
    public async Task File_without_a_delivery_requires_ready_state_and_the_original_owner(short state, bool owner)
    {
        var actor = User(NgbSystemPermissions.AttachmentsRead);
        _features.Setup(x => x.RequireAsync(NgbFeatures.Communications, default)).Returns(Task.CompletedTask);
        _access.Setup(x => x.GetSnapshotAsync(default)).ReturnsAsync(actor);
        var access = Create();
        var repository = new Mock<ICommunicationHistoryRepository>(MockBehavior.Strict);
        var id = Guid.NewGuid();
        var file = new CommunicationBinding(id, null, id, "snapshot", "file.xlsx", "application/octet-stream",
            1, "unavailable", null);
        var ownerKey = owner ? CommunicationAccess.Actor(actor) : "other";
        repository.Setup(x => x.FileAsync(id, false, default)).ReturnsAsync(
            new StoredCommunicationFile(file, Order, ownerKey, state, null));
        var providers = new CommunicationProviders([]);
        var templates = new CommunicationTemplates([]);
        var history = new CommunicationHistory(access, repository.Object, providers, templates, new CommunicationHistoryOptions());
        var preparation = new CommunicationPreparation(access, templates, providers, []);
        var files = new CommunicationFiles(access, preparation, history, templates, repository.Object,
            Mock.Of<IAttachmentRepository>(), Mock.Of<IUnitOfWork>(), [], new DeliveryOptions(), TimeProvider.System);

        var download = () => files.ResolveDownloadAsync(id, default);

        await download.Should().ThrowAsync<CommunicationNotFoundException>();
        repository.Verify(x => x.FileAsync(id, false, default), Times.Once);
        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Empty_history_includes_visible_registered_and_historical_types_independently_of_search_filters()
    {
        var unused = Order with { TypeCode = "example.unused" };
        var actor = User(NgbSystemPermissions.CommunicationsView,
            CommunicationAccess.Key(unused, NgbPermissionActions.View),
            CommunicationAccess.Key(unused, NgbPermissionActions.ViewCommunications),
            CommunicationAccess.Key(Order, NgbPermissionActions.View),
            CommunicationAccess.Key(Order, NgbPermissionActions.ViewCommunications),
            CommunicationAccess.Key(Catalog, NgbPermissionActions.View),
            CommunicationAccess.Key(Catalog, NgbPermissionActions.ViewCommunications));
        _features.Setup(x => x.RequireAsync(NgbFeatures.Communications, default)).Returns(Task.CompletedTask);
        _access.Setup(x => x.GetSnapshotAsync(default)).ReturnsAsync(actor);
        _objects.Setup(x => x.ResolveAsync(Order, default)).ReturnsAsync(new ResolvedBusinessObject(Order, "SO-42"));
        var documents = new Mock<IDocumentTypeRegistry>(MockBehavior.Strict);
        documents.Setup(x => x.GetAll()).Returns([
            new(Order.TypeCode, [], new("Sales Order")),
            new(unused.TypeCode, [], new("Unused")),
            new("example.secret", [], new("Restricted")),
            new("example.none", [], null),
            new("example.code", [], new("example.code"))
        ]);
        var catalogs = new Mock<ICatalogTypeRegistry>(MockBehavior.Strict);
        catalogs.Setup(x => x.All()).Returns([new(Catalog.TypeCode, "Partner", [], new("parties", "name"), new(1, "hash"))]);
        var repository = new Mock<ICommunicationHistoryRepository>(MockBehavior.Strict);
        repository.Setup(x => x.ReadAsync(It.Is<DeliveryHistoryQuery>(q =>
                q.Status == DeliveryStatus.RetryScheduled && q.Source == CommunicationSource.BusinessObject), default))
            .ReturnsAsync(Array.Empty<HistoryRecord>());
        repository.Setup(x => x.VisibleHistoryTypesAsync(
                It.Is<HistoryScope>(s => s.UserId == actor.UserId && !s.ViewAll),
                It.Is<string[]>(codes => codes.Length == 2 && codes.Contains(Catalog.TypeCode) && codes.Contains(unused.TypeCode)),
                default))
            .ReturnsAsync([new HistoryRecordType(Catalog.Kind, Catalog.TypeCode)]);
        var templates = new CommunicationTemplates([
            new CommunicationDefinition("case.abc", "Case", Order.Kind, Order.TypeCode,
                NotificationDeliveryChannel.Email, typeof(CommunicationAccessTests), "valid.json")
        ]);
        var history = new CommunicationHistory(
            Create(), repository.Object, new CommunicationProviders([]), templates,
            new CommunicationHistoryOptions(documents.Object, catalogs.Object));

        var result = await history.SearchAsync(
            new HistorySearchDto(Order, Status: "RetryScheduled", Source: "BusinessObject"), default);

        result.Items.Should().BeEmpty();
        result.TargetDisplay.Should().Be("SO-42");
        result.Options!.RecordTypes.Select(x => x.Label).Should().Equal("Partner", "Sales Order");
        result.Options.Statuses.Should().ContainSingle(x => x.Value == "RetryScheduled" && x.Label == "Retry Scheduled");
        result.Options.Sources.Should().ContainSingle(x => x.Value == "WorkCenter" && x.Label == "Work Center");
        result.Options.Sources.Should().ContainSingle(x => x.Value == "PlatformJob" && x.Label == "Background Job");
        result.Options.Channels.Should().ContainSingle(x => x.Value == "Sms" && x.Label == "SMS");
        result.Options.Channels.Should().NotContain(x => x.Value == "InApp");
        _objects.Verify(x => x.ResolveAsync(Order, default), Times.Once);
    }

    [Fact]
    public async Task History_accepts_the_full_sender_key_without_expanding_other_filters()
    {
        var sender = new string('s', 512);
        var provider = new CommunicationProvider(NotificationDeliveryChannel.Sms, "example", sender);
        var providers = new CommunicationProviders([provider]);
        var actor = User(NgbSystemPermissions.CommunicationsView);
        _features.Setup(x => x.RequireAsync(NgbFeatures.Communications, default)).Returns(Task.CompletedTask);
        _access.Setup(x => x.GetSnapshotAsync(default)).ReturnsAsync(actor);
        var repository = new Mock<ICommunicationHistoryRepository>(MockBehavior.Strict);
        repository.Setup(x => x.ReadAsync(It.Is<DeliveryHistoryQuery>(q => q.Sender == sender), default))
            .ReturnsAsync(Array.Empty<HistoryRecord>());
        var history = new CommunicationHistory(
            Create(), repository.Object, providers, new CommunicationTemplates([]), new CommunicationHistoryOptions());

        await history.SearchAsync(new HistorySearchDto(Sender: sender), default);

        var tooLong = () => history.SearchAsync(new HistorySearchDto(Sender: sender + "s"), default);
        var search = () => history.SearchAsync(new HistorySearchDto(Search: new string('s', 257)), default);
        await tooLong.Should().ThrowAsync<NgbArgumentInvalidException>();
        await search.Should().ThrowAsync<NgbArgumentInvalidException>();
        repository.Verify(x => x.ReadAsync(It.IsAny<DeliveryHistoryQuery>(), default), Times.Once);
    }

    [Theory]
    [InlineData(DeliveryStatus.Accepted, true)]
    [InlineData(DeliveryStatus.Failed, true)]
    [InlineData(DeliveryStatus.Unknown, true)]
    [InlineData(DeliveryStatus.Queued, false)]
    [InlineData(DeliveryStatus.Processing, false)]
    [InlineData(DeliveryStatus.RetryScheduled, false)]
    [InlineData((DeliveryStatus)7, false)]
    public void Only_known_terminal_deliveries_can_be_considered_for_resend(DeliveryStatus status, bool terminal)
    {
        status.IsTerminal().Should().Be(terminal);
    }

    [Theory]
    [InlineData(NotificationDeliveryChannel.Push, "Title")]
    [InlineData(NotificationDeliveryChannel.Messenger, null)]
    public async Task Private_channels_use_linked_destinations_without_exposing_them_in_the_composer(
        NotificationDeliveryChannel channel,
        string? title)
    {
        var actor = User(CommunicationAccess.Key(Order, NgbPermissionActions.View),
            CommunicationAccess.Key(Order, NgbPermissionActions.SendCommunication),
            CommunicationAccess.Key(Order, NgbPermissionActions.SendCommunicationToCustomRecipient));
        _objects.Setup(x => x.ResolveAsync(Order, default)).ReturnsAsync(new ResolvedBusinessObject(Order, null));
        _documents.Setup(x => x.GetAsync(Order.Id, default)).ReturnsAsync(new DocumentRecord
        {
            Id = Order.Id,
            TypeCode = Order.TypeCode,
            DateUtc = DateTime.UnixEpoch,
            Status = DocumentStatus.Posted,
            Version = 1
        });
        var provider = new CommunicationProvider(channel, "example", "sender") { ChannelLabel = "Team alerts" };
        var request = new PrepareCommunicationDto(Order, "case.abc", new(2026, 1, 1), new(2026, 1, 31));
        var recipient = new BusinessRecipient(Guid.NewGuid(), "Operator", "private-destination");
        var scenario = new Mock<ICommunicationScenario>(MockBehavior.Strict);
        scenario.SetupGet(x => x.Code).Returns(request.Definition);
        scenario.Setup(x => x.ResolveAsync(request, false, default)).ReturnsAsync(
            new ScenarioData("Order", [recipient], "30", "USD", AsOf: request.To));
        var service = CreateService(actor, Mock.Of<ICommunicationHistoryRepository>(), Order, provider, scenario.Object);

        var option = (await service.CapabilitiesAsync(Order, default)).Scenarios.Should().ContainSingle().Which;
        option.ChannelLabel.Should().Be(provider.ChannelLabel);
        option.SubjectLabel.Should().Be(title);
        option.AddressInputType.Should().BeNull();
        option.CustomRecipient.Should().BeFalse();
        option.AllowsAttachments.Should().BeFalse();

        var prepared = await service.PrepareAsync(request, default);
        prepared.Manual.Should().BeNull();
        var draft = prepared.Recipients.Should().ContainSingle().Which;
        draft.Valid.Should().BeTrue();
        draft.Address.Should().BeNull();
        var edit = new RecipientEditDto(recipient.Id, draft.Name, "forged", draft.Subject, draft.Message);
        var preview = new PreviewCommunicationDto(request, prepared.Version, [edit], []);

        var result = await service.PreviewAsync(preview, null, default);
        result.Preview.Recipients.Should().ContainSingle().Which.Address.Should().BeEmpty();
        var manual = preview with { Recipients = [edit with { RecipientId = null }] };
        var unauthorized = () => service.PreviewAsync(manual, null, default);
        await unauthorized.Should().ThrowAsync<NgbPermissionDeniedException>();
    }

    private CommunicationService CreateService(
        PermissionSnapshot actor,
        ICommunicationHistoryRepository records,
        BusinessObjectRef registered,
        CommunicationProvider? provider = null,
        ICommunicationScenario? scenario = null)
    {
        _features.Setup(x => x.RequireAsync(NgbFeatures.Communications, default)).Returns(Task.CompletedTask);
        _access.Setup(x => x.GetSnapshotAsync(default)).ReturnsAsync(actor);
        var access = Create();
        var templates = new CommunicationTemplates([
            new CommunicationDefinition("case.abc", "Case", registered.Kind, registered.TypeCode,
                provider?.Channel ?? NotificationDeliveryChannel.Email, typeof(CommunicationAccessTests),
                provider is null ? "valid.json" : "nohtml.json", AllowCustomRecipient: true)
        ]);
        var providers = new CommunicationProviders(provider is null ? [] : [provider]);
        var preparation = new CommunicationPreparation(access, templates, providers, scenario is null ? [] : [scenario]);
        var history = new CommunicationHistory(access, records, providers, templates, new CommunicationHistoryOptions());
        var operations = Mock.Of<ICommunicationRepository>();
        var uow = Mock.Of<IUnitOfWork>();
        var limits = new DeliveryOptions();
        var queue = new CommunicationQueue(uow, operations, Mock.Of<ICommunicationOutbox>(), providers, TimeProvider.System);
        var files = new CommunicationFiles(access, preparation, history, templates, records,
            Mock.Of<IAttachmentRepository>(), uow, [], limits, TimeProvider.System);

        return new CommunicationService(access, templates, providers, preparation, queue, history, files, records,
            operations, uow, Mock.Of<IAuditLogService>(), limits, []);
    }

    private CommunicationAccess Create()
        => new(_access.Object, _features.Object, _objects.Object, _documents.Object, _catalogs.Object, _items.Object);

    private static PermissionSnapshot User(params NgbPermissionKey[] permissions)
        => new(Guid.NewGuid(), "reader", true, true, false, 1, permissions);
}
