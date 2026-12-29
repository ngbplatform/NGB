namespace NGB.Communications.Smtp.Configuration;

public sealed class SmtpOptions
{
    public string? Host { get; init; }
    public int Port { get; init; } = 587;
    public SmtpSecurity Security { get; init; } = SmtpSecurity.StartTls;
    public string? Username { get; init; }
    public string? Password { get; init; }
    public bool Anonymous { get; init; }
    public int ConnectTimeoutSeconds { get; init; } = 15;
    public int StreamTimeoutSeconds { get; init; } = 60;
    public int FinalResponseTimeoutSeconds { get; init; } = 60;
}
