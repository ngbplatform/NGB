namespace NGB.Tools.Diagnostics;

/// <summary>
/// The report filter passes a linked token through MVC. Preserve its origin for
/// diagnostics without changing the token or coupling the runtime to HTTP.
/// </summary>
internal sealed class ReportDeadline : IDisposable
{
    private static readonly AsyncLocal<ReportDeadline?> Current = new();

    private readonly ReportDeadline? _previous;
    private readonly CancellationToken _execution;
    private readonly CancellationToken _client;

    internal ReportDeadline(CancellationToken execution, CancellationToken client)
    {
        _previous = Current.Value;
        _execution = execution;
        _client = client;
        Current.Value = this;
    }

    internal static bool HasExpired(CancellationToken ct)
        => Current.Value is { } deadline
            && ct == deadline._execution
            && ct.IsCancellationRequested
            && !deadline._client.IsCancellationRequested;

    public void Dispose() => Current.Value = _previous;
}
