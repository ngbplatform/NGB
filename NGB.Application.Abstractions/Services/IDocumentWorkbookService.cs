namespace NGB.Application.Abstractions.Services;

public interface IDocumentWorkbookService
{
    Task WriteAsync(string documentType, Guid id, Stream destination, CancellationToken ct);
}
