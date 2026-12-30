namespace NGB.Communications.Storage;

public interface ICommunicationSnapshotStorage
{
    Task WriteAsync(string key, Stream source, long length, CancellationToken ct);

    /// <summary>Returns a readable, seekable stream owned by the caller.</summary>
    /// <exception cref="CommunicationSnapshotNotFoundException">The object no longer exists.</exception>
    /// <exception cref="InvalidCommunicationSnapshotException">The stored content does not match the snapshot.</exception>
    Task<Stream> OpenReadAsync(string key, long length, CancellationToken ct);

    Task DeleteAsync(string key, CancellationToken ct);
}
