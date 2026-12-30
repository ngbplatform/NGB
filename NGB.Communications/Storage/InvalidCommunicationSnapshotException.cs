using NGB.Tools.Exceptions;

namespace NGB.Communications.Storage;

/// <summary>The stored bytes do not match the expected attachment snapshot.</summary>
public sealed class InvalidCommunicationSnapshotException()
    : NgbValidationException("The communication attachment is invalid.", Code)
{
    public const string Code = "ngb.communications.invalid_snapshot";
}
