using NGB.Communications.Delivery;

namespace NGB.Communications.Configuration;

public sealed record CommunicationConfigurationIssue(NotificationDeliveryChannel Channel, string Reason);
