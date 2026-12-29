using NGB.Communications.Delivery;
using NGB.Contracts.Communications;

namespace NGB.Persistence.Communications;

/// <summary>Compatibility entry point for existing repository callers and implementations.</summary>
public sealed record HistoryQuery(
    HistoryScope Scope,
    HistorySearchDto Filters,
    short? Channel,
    short? Source,
    short? Status,
    DateTime? AfterUtc,
    Guid? AfterId,
    Guid? DeliveryId = null)
{
    public DeliveryHistoryQuery ToQuery()
        => new(
            Scope,
            DeliveryId,
            Filters.Target,
            Filters.Ascending,
            AfterUtc,
            AfterId,
            Filters.FromUtc,
            Filters.UntilUtc,
            (NotificationDeliveryChannel?)Channel,
            (CommunicationSource?)Source,
            (DeliveryStatus?)Status,
            Filters.Search,
            Filters.Sender,
            Filters.TypeCode,
            Filters.Template,
            Filters.Provider,
            Filters.HasFiles);

    internal static HistoryQuery FromQuery(DeliveryHistoryQuery query)
    {
        var filters = new HistorySearchDto(
            query.Target,
            null,
            query.Ascending,
            query.FromUtc,
            query.UntilUtc,
            query.Channel?.ToString(),
            query.Status?.ToString(),
            query.Source?.ToString(),
            query.Search,
            query.Sender,
            query.TypeCode,
            query.Template,
            query.Provider,
            query.HasFiles);

        return new HistoryQuery(
            query.Scope,
            filters,
            (short?)query.Channel,
            (short?)query.Source,
            (short?)query.Status,
            query.AfterUtc,
            query.AfterId,
            query.DeliveryId);
    }
}
