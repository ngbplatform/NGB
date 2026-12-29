using NGB.Accounting.Documents;
using NGB.Application.Abstractions.BusinessObjects;
using NGB.Application.Abstractions.Services;
using NGB.Contracts.BusinessObjects;
using NGB.Core.Documents;
using NGB.Core.Security;
using NGB.Runtime.Documents;
using NGB.Runtime.Security;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.BusinessObjects;

internal interface IDocumentReferenceResolver
{
    // A custom document service can authorize the full object without returning its registry header.
    Task<DocumentRecord?> ResolveDocumentAsync(BusinessObjectRef target, bool forUpdate, CancellationToken ct);
}

internal sealed class BusinessObjectResolver(
    ICatalogService catalogs,
    IDocumentService documents,
    IGeneralJournalEntryUiService journals,
    INgbAccessChecker access)
    : IBusinessObjectResolver, IDocumentReferenceResolver
{
    private const int MaxTypeCodeLength = 200;

    private async Task RequireAccessAsync(BusinessObjectRef target, CancellationToken ct)
    {
        if (!Enum.IsDefined(target.Kind))
            throw new BusinessObjectException("business_object.unsupported_kind", "Unsupported business object kind.");

        if (!HasIdAndTypeCode(target))
            throw new BusinessObjectException("business_object.invalid_reference", "A valid object ID and canonical type code are required.");

        var journal = target.TypeCode == AccountingDocumentTypeCodes.GeneralJournalEntry;
        if ((target.Kind == BusinessObjectKind.GeneralJournalEntry) != journal)
            throw new BusinessObjectException("business_object.invalid_type", "The type code does not match the business object kind.");

        await access.RequireAsync(
            target.Kind == BusinessObjectKind.CatalogItem
                ? NgbResourceKinds.Catalog
                : NgbResourceKinds.Document,
            target.TypeCode,
            NgbPermissionActions.View,
            ct);
    }

    public async Task<DocumentRecord?> ResolveDocumentAsync(
        BusinessObjectRef target,
        bool forUpdate,
        CancellationToken ct)
    {
        if (target.Kind != BusinessObjectKind.Document || documents is not IDocumentReferenceReader reader)
        {
            await ResolveAsync(target, ct);
            return null;
        }

        await RequireAccessAsync(target, ct);

        try
        {
            await RequireDocumentTypeAsync(target, ct);

            return await reader.GetReferenceAsync(target.TypeCode, target.Id, forUpdate, ct);
        }
        catch (NgbException ex) when (ex.Kind == NgbErrorKind.NotFound)
        {
            throw NotFound();
        }
    }

    private async Task RequireDocumentTypeAsync(BusinessObjectRef target, CancellationToken ct)
        => RequireCanonical(target.TypeCode, (await documents.GetTypeMetadataAsync(target.TypeCode, ct)).DocumentType);

    public async Task<ResolvedBusinessObject> ResolveAsync(BusinessObjectRef target, CancellationToken ct)
    {
        await RequireAccessAsync(target, ct);

        try
        {
            string? display;
            switch (target.Kind)
            {
                case BusinessObjectKind.CatalogItem:
                    RequireCanonical(
                        target.TypeCode,
                        (await catalogs.GetTypeMetadataAsync(target.TypeCode, ct)).CatalogType);
                    display = (await catalogs.GetByIdAsync(target.TypeCode, target.Id, ct)).Display;
                    break;
                case BusinessObjectKind.Document:
                    await RequireDocumentTypeAsync(target, ct);
                    display = (await documents.GetByIdAsync(target.TypeCode, target.Id, ct)).Display;
                    break;
                default:
                    await journals.GetByIdAsync(target.Id, ct);
                    display = null;
                    break;
            }

            return new(target, display);
        }
        catch (NgbException ex) when (ex.Kind == NgbErrorKind.NotFound)
        {
            throw NotFound();
        }
    }

    private static BusinessObjectException NotFound()
        => new("business_object.not_found", "Business object was not found.", NgbErrorKind.NotFound);

    internal static bool HasIdAndTypeCode(BusinessObjectRef target) => target.Id != Guid.Empty
        && !string.IsNullOrWhiteSpace(target.TypeCode)
        && target.TypeCode.Length <= MaxTypeCodeLength;

    private static void RequireCanonical(string supplied, string canonical)
    {
        if (!string.Equals(supplied, canonical, StringComparison.Ordinal))
            throw new BusinessObjectException("business_object.invalid_type", "Use the canonical business object type code.");
    }
}

internal sealed class BusinessObjectException(string code, string message, NgbErrorKind kind = NgbErrorKind.Validation)
    : NgbException(message, code, kind);
