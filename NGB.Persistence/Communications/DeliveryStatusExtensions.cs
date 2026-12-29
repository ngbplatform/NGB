namespace NGB.Persistence.Communications;

public static class DeliveryStatusExtensions
{
    public static bool IsTerminal(this DeliveryStatus status)
        => status is DeliveryStatus.Accepted or DeliveryStatus.Failed or DeliveryStatus.Unknown;
}
