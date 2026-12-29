using NGB.Communications.Delivery;
using NGB.Contracts.BusinessObjects;

namespace NGB.Definitions.Communications;

public sealed record CommunicationDefinition(
    string Code,
    string Label,
    BusinessObjectKind Kind,
    string TypeCode,
    NotificationDeliveryChannel Channel,
    Type ResourceOwner,
    string ResourceName,
    bool AllowCustomRecipient = false,
    string? ReportCode = null,
    bool PrintDocument = false,
    bool RequiresPeriod = false);
