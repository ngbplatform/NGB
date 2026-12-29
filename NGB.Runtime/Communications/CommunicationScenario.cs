using NGB.Contracts.Communications;

namespace NGB.Runtime.Communications;

public sealed record BusinessRecipient(Guid Id, string? Name, string? Address);

public sealed record ScenarioData(
    string Display,
    IReadOnlyList<BusinessRecipient> Recipients,
    string? Amount = null,
    string? Currency = null,
    bool Active = true,
    DateOnly? AsOf = null);

public interface ICommunicationScenario
{
    string Code { get; }

    Task<ScenarioData> ResolveAsync(PrepareCommunicationDto request, bool lockForSend, CancellationToken ct);
}

public interface ICommunicationWorkbook
{
    string Code { get; }

    Task<string> GenerateAsync(PrepareCommunicationDto request, Stream destination, CancellationToken ct);
}
