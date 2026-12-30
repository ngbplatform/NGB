namespace NGB.Communications.Messages;

/// <summary>Limits on a queued message, independent of the interactive composer and HTTP envelope.</summary>
public static class CommunicationMessageLimits
{
    public const int MaxRecipients = 10_000;
    public const int MaxSubjectBytes = 998;
    public const int MaxTextBytes = 256 * 1024;
    public const int MaxHtmlBytes = 1024 * 1024;
    public const long MaxAttachmentBytes = 100L * 1024 * 1024;
    public const int MaxMetadataBytes = 8 * 1024;
    public const int MaxSenderKeyLength = 512;
}
