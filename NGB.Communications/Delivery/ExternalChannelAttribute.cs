using NGB.Communications.Destinations;
using NGB.Tools.Extensions;

namespace NGB.Communications.Delivery;

/// <summary>Describes the message fields supported by an external sender contract.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class ExternalChannelAttribute(Type senderType) : Attribute
{
    private static readonly Dictionary<NotificationDeliveryChannel, ExternalChannelAttribute?> Profiles
        = Enum.GetValues<NotificationDeliveryChannel>()
            .ToDictionary(channel => channel, EnumExtensions.GetAttribute<NotificationDeliveryChannel, ExternalChannelAttribute>);

    public Type SenderType { get; } = senderType;
    public string? SubjectLabel { get; init; }
    public string? AddressInputType { get; init; }
    public bool RequiresSubject { get; init; }
    public bool RequiresHtml { get; init; }
    public bool SupportsAttachments { get; init; }

    // Opaque destinations are supplied by the scenario and must stay on the server.
    public bool PrivateDestination => AddressInputType is null;

    public static ExternalChannelAttribute? For(NotificationDeliveryChannel channel)
        => Profiles.GetValueOrDefault(channel);

    public bool IsValidAddress(string? value)
        => AddressInputType switch
        {
            "email" => CommunicationAddress.IsMailbox(value),
            "tel" => CommunicationAddress.IsSmsNumber(value),
            null or "text" => !string.IsNullOrWhiteSpace(value) && value.Length <= 2048 && CommunicationAddress.IsHeader(value),
            _ => false
        };
}
