namespace NGB.Communications.Providers;

/// <summary>Optional allowlist of fixed diagnostic codes safe to retain in delivery history.</summary>
public interface ICommunicationDiagnosticCodes
{
    bool IsSafeCode(string code);
}
