using NGB.Attachments;
using NGB.Communications.Storage;
using NGB.Persistence.Communications;
using static NGB.Runtime.Communications.CommunicationFiles;

namespace NGB.Runtime.Communications;

internal sealed class CommunicationStorage(
    ICommunicationSnapshotStorage? storage = null,
    ISealedAttachmentReader? reader = null)
{
    public bool CanWrite => storage is not null;

    public Task WriteAsync(CommunicationBinding file, Stream stream, CancellationToken ct)
        => (storage ?? throw Invalid()).WriteAsync(file.StorageKey, stream, file.SizeBytes, ct);

    public async Task CheckAsync(IReadOnlyList<CommunicationBinding> files, CancellationToken ct)
    {
        foreach (var file in files)
        {
            await using var stream = await OpenVerifiedAsync(file, ct);
        }
    }

    public async Task<Stream> OpenVerifiedAsync(CommunicationBinding file, CancellationToken ct)
    {
        Stream? stream = null;
        try
        {
            stream = await OpenAsync(file, ct);

            if (!await SnapshotIntegrity.MatchesAsync(stream, file.SizeBytes, file.VersionTag, ct))
                throw Invalid();

            return stream;
        }
        catch (Exception error)
        {
            if (stream is not null)
                await stream.DisposeAsync();

            ct.ThrowIfCancellationRequested();

            Exception? mapped = error switch
            {
                FileNotFoundException => new CommunicationSnapshotNotFoundException(),
                InvalidDataException or EndOfStreamException => new InvalidCommunicationSnapshotException(),
                IOException => new AttachmentStorageUnavailableException(),
                _ => null
            };

            if (mapped is null)
                throw;

            throw mapped;
        }
    }

    private Task<Stream> OpenAsync(CommunicationBinding file, CancellationToken ct)
        => file.SnapshotId.HasValue
            ? (storage ?? throw Invalid()).OpenReadAsync(file.StorageKey, file.SizeBytes, ct)
            : (reader ?? throw Invalid()).OpenReadAsync(file.StorageKey, file.SizeBytes, ct);
}
