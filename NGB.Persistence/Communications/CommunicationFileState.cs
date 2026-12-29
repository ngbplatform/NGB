namespace NGB.Persistence.Communications;

/// <summary>Persisted attachment states. The numeric values are part of the storage contract.</summary>
public enum CommunicationFileState : short
{
    Uploading = 1,
    Ready = 2,
    Bound = 3,
    PendingDeletion = 4
}
