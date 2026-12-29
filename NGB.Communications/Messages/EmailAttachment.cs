namespace NGB.Communications.Messages;

public sealed record EmailAttachment(
    string FileName,
    string ContentType,
    long Length,
    Func<CancellationToken, Task<Stream>> OpenReadAsync);
