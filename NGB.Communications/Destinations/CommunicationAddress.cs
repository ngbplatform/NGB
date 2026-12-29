using System.Net.Mail;

namespace NGB.Communications.Destinations;

public static class CommunicationAddress
{
    private const int MaxMailboxLength = 254;
    private const int MaxDisplayNameLength = 256;
    private const int MinPhoneDigits = 7;
    private const int MaxPhoneDigits = 15;

    public static bool IsHeader(string? value) => value is null || !value.Any(char.IsControl);

    public static bool IsMailbox(string? value)
        => value is { Length: > 0 and <= MaxMailboxLength } && IsHeader(value)
            && MailAddress.TryCreate(value, out var address)
            && string.Equals(value, address.Address, StringComparison.Ordinal)
            && !address.User.Any(char.IsWhiteSpace);

    public static bool IsDisplayName(string? value)
        => value is null || (value.Length <= MaxDisplayNameLength && IsHeader(value));

    public static bool IsSmsNumber(string? value)
        => value is { Length: >= MinPhoneDigits + 1 and <= MaxPhoneDigits + 1 }
            && value[0] == '+'
            && value.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;
}
