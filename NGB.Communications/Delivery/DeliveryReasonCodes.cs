namespace NGB.Communications.Delivery;

/// <summary>Transport-independent codes recorded in delivery history.</summary>
public static class DeliveryReasonCodes
{
    public const string Accepted = "accepted";
    public const string AttachmentLimit = "attachment_limit";
    public const string AttachmentsUnsupported = "attachments_unsupported";
    public const string AttachmentUnavailable = "attachment_unavailable";
    public const string AuthenticationRequired = "authentication_required";
    public const string HandoffUnknown = "handoff_unknown";
    public const string InvalidDispatch = "invalid_dispatch";
    public const string InvalidSnapshot = "invalid_snapshot";
    public const string OwnershipLost = "ownership_lost";
    public const string PermanentFailure = "permanent_failure";
    public const string ProviderUnavailable = "provider_unavailable";
    public const string Stopping = "stopping";
    public const string TemporaryFailure = "temporary_failure";
    public const string Unknown = "unknown";
}
