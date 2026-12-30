namespace NGB.Contracts.WorkCenter;

public sealed record NotificationDeliveryPreferenceDto(
    string Code,
    WorkCenterPreferenceKind Kind,
    string DisplayName,
    string Category,
    string Channel,
    bool IsEnabled,
    bool DefaultEnabled,
    bool UserCanDisable,
    bool IsMandatory,
    string? Description,
    long Version,
    string? UnavailableReason)
{
    public string? ChannelLabel { get; init; }
}

public sealed record UpdateDeliveryPreferenceDto(string Code, string Channel, bool IsEnabled, long Version);

public sealed record UpdateDeliveryPreferencesDto(IReadOnlyList<UpdateDeliveryPreferenceDto> Preferences);
