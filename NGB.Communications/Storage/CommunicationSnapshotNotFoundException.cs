using NGB.Tools.Exceptions;

namespace NGB.Communications.Storage;

/// <summary>The requested object no longer exists. Retrying the same snapshot cannot restore it.</summary>
public sealed class CommunicationSnapshotNotFoundException()
    : NgbNotFoundException("Communication attachment not found.", Code)
{
    public const string Code = "ngb.communications.snapshot_not_found";
}
