namespace NGB.Communications.Smtp;

internal static class SmtpReasonCodes
{
    public const string Unconfirmed = "smtp_unconfirmed";
    public const string Rejected = "smtp_rejected";
    public const string Temporary = "smtp_temporary";
    public const string Connect = "smtp_connect";
    public const string AuthenticationTemporary = "smtp_auth_temporary";
    public const string Unavailable = "smtp_unavailable";
    public const string Authentication = "smtp_authentication";
    public const string Accepted = "smtp_accepted";
    public const string ConfigurationIncomplete = "smtp_configuration_incomplete";
}
