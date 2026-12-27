using System.Buffers.Binary;

namespace NGB.OpenTelemetry.Http;

/// <summary>
/// All three OTLP Export responses use field 1 for partial_success and its field 1
/// for the rejected item count. Skip unknown fields without decoding error text.
/// </summary>
internal static class OtlpAcknowledgement
{
    private const int GrpcHeaderBytes = 5;
    private const int PartialSuccess = (1 << 3) | 2;
    private const int RejectedCount = 1 << 3;

    public static long Rejected(ReadOnlySpan<byte> response, bool grpc)
    {
        if (grpc)
        {
            if (response.Length < GrpcHeaderBytes
                || response[0] != 0
                || BinaryPrimitives.ReadInt32BigEndian(response[1..]) != response.Length - GrpcHeaderBytes)
            {
                return 0;
            }

            response = response[GrpcHeaderBytes..];
        }

        while (ReadField(ref response, out var tag, out _, out var partial))
        {
            if (tag != PartialSuccess)
                continue;

            while (ReadField(ref partial, out var field, out var count, out _))
            {
                if (field == RejectedCount && count <= long.MaxValue)
                    return (long)count;
            }
        }

        return 0;
    }

    private static bool ReadField(
        ref ReadOnlySpan<byte> data,
        out ulong tag,
        out ulong value,
        out ReadOnlySpan<byte> bytes)
    {
        bytes = default;
        value = 0;
        if (!ReadVarint(ref data, out tag) || tag < 8)
            return false;

        int length;
        switch (tag & 7)
        {
            case 0:
                return ReadVarint(ref data, out value);
            case 1:
                length = sizeof(long);
                break;
            case 2:
                if (!ReadVarint(ref data, out var size) || size > int.MaxValue)
                    return false;

                length = (int)size;
                break;
            case 5:
                length = sizeof(int);
                break;
            default:
                return false;
        }

        if (length > data.Length)
            return false;

        bytes = data[..length];
        data = data[length..];

        return true;
    }

    private static bool ReadVarint(ref ReadOnlySpan<byte> data, out ulong result)
    {
        result = 0;
        for (var shift = 0; !data.IsEmpty; shift += 7)
        {
            var current = data[0];
            data = data[1..];
            if (shift == 63 && current > 1)
                return false;

            result |= (ulong)(current & 0x7f) << shift;
            if (current < 0x80)
                return true;
        }

        return false;
    }
}
