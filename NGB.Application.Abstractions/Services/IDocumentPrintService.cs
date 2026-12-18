using NGB.Contracts.Output;

namespace NGB.Application.Abstractions.Services;

public interface IDocumentPrintService
{
    Task<DocumentPrintPreview> PrepareAsync(string documentType, Guid id, CancellationToken ct);
}
