using NGB.Communications.Delivery;

namespace NGB.Communications.Configuration;

public static class CommunicationConfiguration
{
    public const string Section = "Communications";
    public const string FeatureKey = "FeatureManagement:" + Section;
    public const string EmailSection = Section + ":" + nameof(NotificationDeliveryChannel.Email);

    public static string ChannelSection(NotificationDeliveryChannel channel) => $"{Section}:{channel}";
}
