namespace NGB.Communications.Messages;

public sealed record EmailMessage(
    string MessageId,
    string FromAddress,
    string? FromName,
    string? ReplyTo,
    string Address,
    string? Name,
    string Subject,
    string Text,
    string Html,
    IReadOnlyList<EmailAttachment> Attachments);
