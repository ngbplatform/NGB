using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NGB.Application.Abstractions.BusinessObjects;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Communications.Providers;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Core.Documents;
using NGB.Core.Features;
using NGB.Core.Security;
using NGB.Definitions.Communications;
using NGB.Persistence.Attachments;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.AuditLog;
using NGB.Runtime.BusinessObjects;
using NGB.Runtime.Communications;
using NGB.Runtime.Security;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.Runtime.Tests.Communications;

public sealed partial class CommunicationAccessTests
{
    private static readonly BusinessRecipient Contact = new(Guid.NewGuid(), "Contact", "user@example.test");
    private static readonly ScenarioData Data = new("Order", [Contact], "10", "USD", AsOf: new(2026, 1, 1));

    private readonly Mock<ICommunicationHistoryRepository> _records = new();
    private readonly Mock<ICommunicationRepository> _operations = new();
    private readonly Mock<ICommunicationScenario> _scenario = new();
    private readonly References _references = new();

    private sealed class References : IBusinessObjectResolver, IDocumentReferenceResolver
    {
        public DocumentRecord? Document { get; set; }

        public Task<DocumentRecord?> ResolveDocumentAsync(BusinessObjectRef target, bool forUpdate, CancellationToken ct)
            => Task.FromResult(target == Order ? Document : null);

        public Task<ResolvedBusinessObject> ResolveAsync(BusinessObjectRef target, CancellationToken ct)
            => throw new InvalidOperationException("Expected a document reference lookup.");
    }

    private sealed record Composer(
        CommunicationPreparation Preparation,
        CommunicationFiles Files,
        CommunicationHistory History,
        CommunicationService Messages);

    private Composer CreateComposer(
        PermissionSnapshot actor,
        bool attachments = true,
        bool custom = true,
        bool enabled = true,
        ICommunicationWorkbook? workbook = null,
        DeliveryOptions? limits = null)
    {
        _features.Setup(x => x.RequireAsync(NgbFeatures.Communications, default)).Returns(Task.CompletedTask);
        _features.Setup(x => x.IsEnabledAsync(NgbFeatures.Attachments, default)).ReturnsAsync(true);
        _access.Setup(x => x.GetSnapshotAsync(default)).ReturnsAsync(actor);
        _references.Document = new DocumentRecord
        {
            Id = Order.Id,
            TypeCode = Order.TypeCode,
            DateUtc = DateTime.UnixEpoch,
            Status = DocumentStatus.Posted,
            Version = 1
        };
        _scenario.SetupGet(x => x.Code).Returns(Request.Definition);
        _scenario.Setup(x => x.ResolveAsync(It.IsAny<PrepareCommunicationDto>(), It.IsAny<bool>(), default))
            .ReturnsAsync(Data);

        var access = new CommunicationAccess(_access.Object, _features.Object, _references,
            _documents.Object, _catalogs.Object, _items.Object);
        var templates = new CommunicationTemplates([
            new CommunicationDefinition(Request.Definition, "Case", Order.Kind, Order.TypeCode,
                NotificationDeliveryChannel.Email, typeof(CommunicationAccessTests), "valid.json",
                AllowCustomRecipient: custom, PrintDocument: true)
        ]);
        var provider = new CommunicationProvider(NotificationDeliveryChannel.Email, "example", "sender@example.test",
            AllowsAttachments: attachments) { ChannelLabel = "Mail" };
        var providers = new CommunicationProviders(enabled ? [provider] : []);
        var preparation = new CommunicationPreparation(access, templates, providers, [_scenario.Object]);
        var history = new CommunicationHistory(access, _records.Object, providers, templates,
            new CommunicationHistoryOptions(providers: providers));
        var uow = Mock.Of<IUnitOfWork>();
        var queue = new CommunicationQueue(uow, _operations.Object, Mock.Of<ICommunicationOutbox>(), providers, TimeProvider.System);
        ICommunicationWorkbook[] generators = workbook is null ? [] : [workbook];
        limits ??= new DeliveryOptions();
        var files = new CommunicationFiles(access, preparation, history, templates, _records.Object,
            Mock.Of<IAttachmentRepository>(), uow, generators, limits, TimeProvider.System);
        var messages = new CommunicationService(access, templates, providers, preparation, queue, history, files,
            _records.Object, _operations.Object, uow, Mock.Of<IAuditLogService>(), limits, generators);

        return new Composer(preparation, files, history, messages);
    }

    private static PermissionSnapshot Operator(Guid? userId = null, bool bootstrap = true)
        => new(userId, "operator", true, true, bootstrap, 1,
        [
            NgbSystemPermissions.CommunicationsView,
            NgbSystemPermissions.CommunicationsResend,
            CommunicationAccess.Key(Order, NgbPermissionActions.View),
            CommunicationAccess.Key(Order, NgbPermissionActions.ViewCommunications),
            CommunicationAccess.Key(Order, NgbPermissionActions.Print),
            CommunicationAccess.Key(Order, NgbPermissionActions.SendCommunication),
            CommunicationAccess.Key(Order, NgbPermissionActions.SendCommunicationToCustomRecipient)
        ]);

    [Theory]
    [InlineData("provider")]
    [InlineData("inactive")]
    [InlineData("duplicate")]
    [InlineData("limit")]
    public async Task Missing_providers_and_invalid_scenario_results_are_rejected(string reason)
    {
        var actor = Operator();
        var composer = CreateComposer(actor, enabled: reason != "provider");
        var data = reason switch
        {
            "inactive" => Data with { Active = false },
            "duplicate" => Data with { Recipients = [Contact, Contact] },
            "limit" => Data with
            {
                Recipients = Enumerable.Repeat(Contact, CommunicationRequestLimits.MaxInteractiveRecipients + 1).ToArray()
            },
            _ => Data
        };
        _scenario.Setup(x => x.ResolveAsync(Request, false, default)).ReturnsAsync(data);

        var prepare = () => composer.Preparation.ResolveAsync(actor, Request, null, default);

        await prepare.Should().ThrowAsync<NgbArgumentInvalidException>();
    }

    [Fact]
    public async Task A_lock_for_another_object_and_a_missing_document_are_conflicts()
    {
        var actor = Operator();
        var composer = CreateComposer(actor);
        var wrongLock = () => composer.Preparation.ResolveAsync(actor, Request, new(Catalog, 1), default);

        await wrongLock.Should().ThrowAsync<CommunicationConflictException>();

        _references.Document = null;
        _documents.Setup(x => x.GetAsync(Order.Id, default)).ReturnsAsync((DocumentRecord?)null);
        var missing = () => composer.Preparation.ResolveAsync(actor, Request, null, default);
        await missing.Should().ThrowAsync<CommunicationConflictException>();
        _scenario.Verify(x => x.ResolveAsync(Request, It.IsAny<bool>(), default), Times.Never);
    }

    [Fact]
    public async Task A_scenario_can_disable_custom_addresses_even_for_an_administrator()
    {
        var composer = CreateComposer(Operator(), custom: false);

        var capabilities = await composer.Messages.CapabilitiesAsync(Order, default);
        var prepared = await composer.Messages.PrepareAsync(Request, default);

        capabilities.Scenarios.Should().ContainSingle().Which.CustomRecipient.Should().BeFalse();
        prepared.Manual.Should().BeNull();
    }

    [Fact]
    public async Task A_null_attachment_list_is_not_a_valid_empty_selection()
    {
        var composer = CreateComposer(Operator());
        var prepared = await composer.Messages.PrepareAsync(Request, default);
        var edit = new RecipientEditDto(Contact.Id, null, null, "Title", "Message");
        var request = new PreviewCommunicationDto(Request, prepared.Version, [edit], null!);
        await using var services = new ServiceCollection().AddSingleton(composer.Messages).BuildServiceProvider();
        var operations = new CommunicationOperations(new(services, false), new(services, false), new(), new());

        var preview = () => operations.PreviewAsync(request, default);

        await preview.Should().ThrowAsync<NgbArgumentInvalidException>();
    }
}
