using NGB.Contracts.WorkCenter;

namespace NGB.Application.Abstractions.Services;

public interface IDeliveryPreferences
{
    Task<IReadOnlyList<NotificationDeliveryPreferenceDto>> GetDeliveryPreferencesAsync(CancellationToken ct);
    Task UpdateDeliveryPreferencesAsync(UpdateDeliveryPreferencesDto request, CancellationToken ct);
}
