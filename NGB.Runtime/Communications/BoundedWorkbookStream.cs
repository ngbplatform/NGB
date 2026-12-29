using NGB.Tools.Exceptions;

namespace NGB.Runtime.Communications;

internal sealed class BoundedWorkbookStream(long maximum) : MemoryStream
{
    public override void Write(byte[] buffer, int offset, int count)
    {
        Check(count);
        base.Write(buffer, offset, count);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        Check(buffer.Length);
        base.Write(buffer);
    }

    public override void WriteByte(byte value)
    {
        Check(1);
        base.WriteByte(value);
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Check(buffer.Length);

        return base.WriteAsync(buffer, cancellationToken);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        Check(count);

        return base.WriteAsync(buffer, offset, count, cancellationToken);
    }

    public override void SetLength(long value)
    {
        if (value > maximum)
            throw TooLarge();

        base.SetLength(value);
    }

    private void Check(int count)
    {
        if (Position > maximum - count)
            throw TooLarge();
    }

    private static NgbArgumentInvalidException TooLarge()
        => new("file", "Workbook exceeds the communication size limit.");
}
