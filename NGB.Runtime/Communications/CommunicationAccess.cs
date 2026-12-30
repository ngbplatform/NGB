using NGB.Application.Abstractions.BusinessObjects;
using NGB.Application.Abstractions.Features;
using NGB.Application.Abstractions.Services;
using NGB.Contracts.BusinessObjects;
using NGB.Core.Documents;
using NGB.Core.Features;
using NGB.Core.Security;
using NGB.Definitions.Communications;
using NGB.Persistence.Catalogs;
using NGB.Persistence.Communications;
using NGB.Persistence.Documents;
using NGB.Runtime.BusinessObjects;
using NGB.Runtime.Security;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.Communications;

internal sealed class CommunicationNotFoundException()
    : NgbNotFoundException("Communication not found.", "ngb.communications.not_found");

internal sealed class CommunicationAccess(
    INgbAccessChecker access,
    INgbFeatureService features,
    IBusinessObjectResolver objects,
    IDocumentRepository documents,
    ICatalogRepository catalogs,
    ICatalogService catalogService)
{
    public async Task<PermissionSnapshot> CurrentAsync(CancellationToken ct)
    {
        await features.RequireAsync(NgbFeatures.Communications, ct);
        var snapshot = await access.GetSnapshotAsync(ct);

        if (!snapshot.IsAuthenticated || !snapshot.IsActive || string.IsNullOrWhiteSpace(snapshot.AuthSubject))
            throw new NgbPermissionDeniedException(NgbSystemPermissions.CommunicationsView);

        return snapshot;
    }

    public static string Actor(PermissionSnapshot snapshot) => "actor." + CommunicationQueue.Digest(snapshot.AuthSubject);

    public static void Require(PermissionSnapshot snapshot, NgbPermissionKey permission)
    {
        if (!snapshot.Has(permission))
            throw new NgbPermissionDeniedException(permission);
    }

    public static NgbPermissionKey Key(BusinessObjectRef target, string action)
        => new(
            target.Kind == BusinessObjectKind.CatalogItem
                ? NgbResourceKinds.Catalog
                : NgbResourceKinds.Document,
            target.TypeCode,
            action);

    public static bool CanReadFiles(
        PermissionSnapshot access,
        BusinessObjectRef target,
        CommunicationDefinition definition)
    {
        if (definition.ReportCode is { } report)
        {
            return access.Has(NgbResourceKinds.Report, report, NgbPermissionActions.View)
                && access.Has(NgbResourceKinds.Report, report, NgbPermissionActions.Execute)
                && access.Has(NgbResourceKinds.Report, report, NgbPermissionActions.Export);
        }

        return definition.PrintDocument && access.Has(Key(target, NgbPermissionActions.Print));
    }

    public async Task<bool> CanAttachAsync(PermissionSnapshot snapshot, CancellationToken ct)
        => snapshot.Has(NgbSystemPermissions.AttachmentsRead) && await features.IsEnabledAsync(NgbFeatures.Attachments, ct);

    private async Task<(DocumentRecord? Document, string? Display)> ResolveObjectAsync(
        BusinessObjectRef target,
        bool locked,
        CancellationToken ct)
    {
        if (target.Kind == BusinessObjectKind.Document && objects is IDocumentReferenceResolver resolver)
        {
            var document = await resolver.ResolveDocumentAsync(target, locked, ct);

            return (document, document?.Number);
        }

        var resolved = await objects.ResolveAsync(target, ct);

        return (null, resolved.Display);
    }

    public async Task<long?> VersionAsync(BusinessObjectRef target, bool locked, CancellationToken ct)
    {
        var (document, _) = await ResolveObjectAsync(target, locked, ct);

        if (target.Kind == BusinessObjectKind.CatalogItem)
        {
            var item = locked
                ? await catalogs.GetForUpdateAsync(target.Id, ct)
                : await catalogs.GetAsync(target.Id, ct);

            if (item is not { IsDeleted: false } || item.CatalogCode != target.TypeCode)
                return null;

            var current = await catalogService.GetByIdAsync(target.TypeCode, target.Id, ct);

            return current.IsMarkedForDeletion ? null : item.UpdatedAtUtc.Ticks;
        }

        document ??= locked
            ? await documents.GetForUpdateAsync(target.Id, ct)
            : await documents.GetAsync(target.Id, ct);

        return document is { Status: DocumentStatus.Posted, MarkedForDeletionAtUtc: null } && document.TypeCode == target.TypeCode
            ? document.Version
            : null;
    }

    public async Task<string?> RequireHistoryObjectAsync(
        BusinessObjectRef target,
        PermissionSnapshot snapshot,
        CancellationToken ct)
    {
        Require(snapshot, Key(target, NgbPermissionActions.ViewCommunications));
        var (_, display) = await ResolveObjectAsync(target, false, ct);

        return display;
    }

    public static HistoryScope Scope(PermissionSnapshot snapshot)
    {
        Require(snapshot, NgbSystemPermissions.CommunicationsView);

        return new HistoryScope(
            Actor(snapshot),
            snapshot.UserId,
            snapshot.Has(NgbSystemPermissions.CommunicationsViewAll),
            snapshot.Has(NgbSystemPermissions.CommunicationsViewSystem),
            snapshot.IsBootstrapAdmin,
            Codes(NgbResourceKinds.Document),
            Codes(NgbResourceKinds.Catalog));

        string[] Codes(string kind) => snapshot.Permissions
            .Where(x => x.ResourceKind == kind
                && x.ActionCode == NgbPermissionActions.ViewCommunications
                && snapshot.Has(kind, x.ResourceCode, NgbPermissionActions.View))
            .Select(x => x.ResourceCode)
            .ToArray();
    }
}
