using System.Text.Json.Serialization;
using NGB.Communications.Delivery;

namespace NGB.Communications.Providers;

/// <summary>SenderKey identifies an account across credential rotations. Never include credentials.</summary>
public sealed record CommunicationProvider(
    NotificationDeliveryChannel Channel,
    string Code,
    string SenderKey,
    string? FromName = null,
    string? ReplyTo = null,
    bool AllowsAttachments = false)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ChannelLabel { get; init; }
}
