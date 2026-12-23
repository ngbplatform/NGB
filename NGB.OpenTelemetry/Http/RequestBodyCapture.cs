namespace NGB.OpenTelemetry.Http;

/// <summary>Observe bytes as they pass through the normal serializer or reader, without a second read.</summary>
internal sealed class RequestBodyCapture(int limit, long? declaredLength)
{
    private byte[]? _buffer;

    public long Length { get; private set; }

    public void Append(ReadOnlySpan<byte> bytes)
    {
        var offset = Length;
        Length += bytes.Length;
        if (Length > limit)
        {
            _buffer = null;
            return;
        }

        _buffer ??= new byte[limit];
        bytes.CopyTo(_buffer.AsSpan((int)offset));
    }

    public string? ReadJson()
    {
        if (_buffer is null || (declaredLength.HasValue && declaredLength != Length))
            return null;

        var json = HttpPayload.Json(_buffer.AsMemory(0, (int)Length));
        _buffer = null;

        return json is not null && System.Text.Encoding.UTF8.GetByteCount(json) <= limit ? json : null;
    }
}
