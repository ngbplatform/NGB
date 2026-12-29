using NGB.Contracts.Common;

namespace NGB.Contracts.Communications;

public static class CommunicationRequestLimits
{
    public const int MaxInteractiveRecipients = 100;
    public const int MaxEditedMessageBytes = 64 * 1024;
    public const int MaxHistoryCursorLength = 512;
    public const int MaxHistoryFilterLength = InputTextLimits.MaxSearchLength;
    public const int HistoryPageSize = PagingLimits.DefaultPageSize;
}
