namespace NGB.Communications.Storage;

public interface ICommunicationSnapshotStorage
{
    Task WriteAsync(string key, Stream source, long length, CancellationToken ct);
    Task<Stream> OpenReadAsync(string key, long length, CancellationToken ct);
    Task DeleteAsync(string key, CancellationToken ct);
}
