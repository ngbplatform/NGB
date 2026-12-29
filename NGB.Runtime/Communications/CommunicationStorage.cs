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
        var stream = await OpenAsync(file, ct);
        try
        {
            if (!await SnapshotIntegrity.MatchesAsync(stream, file.SizeBytes, file.VersionTag, ct))
                throw Invalid();

            return stream;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    private Task<Stream> OpenAsync(CommunicationBinding file, CancellationToken ct)
        => file.SnapshotId.HasValue
            ? (storage ?? throw Invalid()).OpenReadAsync(file.StorageKey, file.SizeBytes, ct)
            : (reader ?? throw Invalid()).OpenReadAsync(file.StorageKey, file.SizeBytes, ct);
}
