namespace NGB.BackgroundJobs.Communications;

internal enum ProviderGateState
{
    Closed,
    Open,
    HalfOpen,
    AuthenticationRequired
}
