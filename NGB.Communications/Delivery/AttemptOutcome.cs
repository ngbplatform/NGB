namespace NGB.Communications.Delivery;

public enum AttemptOutcome
{
    Unknown = 0,
    Accepted = 1,
    TemporaryFailure = 2,
    PermanentFailure = 3,
    ProviderUnavailable = 4,
    AuthenticationRequired = 5
}
