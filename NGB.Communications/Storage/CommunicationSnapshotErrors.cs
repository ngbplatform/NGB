namespace NGB.Communications.Storage;

public static class CommunicationSnapshotErrors
{
    /// <summary>Includes the I/O exceptions used by earlier storage providers.</summary>
    public static bool IsPermanent(Exception error)
        => error is CommunicationSnapshotNotFoundException
            or InvalidCommunicationSnapshotException
            or FileNotFoundException
            or InvalidDataException
            or EndOfStreamException;
}
