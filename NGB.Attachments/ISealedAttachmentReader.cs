namespace NGB.Attachments;

/// <summary>Server-side access to a previously authorized sealed object. The caller owns the stream.</summary>
public interface ISealedAttachmentReader
{
    Task<Stream> OpenReadAsync(string storageKey, long length, CancellationToken ct);
}
