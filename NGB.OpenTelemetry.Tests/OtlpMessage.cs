using System.Buffers.Binary;
using System.Text;
using Xunit;

namespace NGB.OpenTelemetry.Tests;

/// <summary>
/// Minimal read-only protobuf decoder for the collector requests inspected by
/// the tests. Unknown fields are skipped by wire type, never by byte search.
/// </summary>
internal sealed class OtlpMessage
{
    private readonly Dictionary<int, List<byte[]>> _fields = [];

    internal OtlpMessage(ReadOnlySpan<byte> payload)
    {
        while (!payload.IsEmpty)
        {
            var tag = ReadVarint(ref payload);
            var field = checked((int)(tag >> 3));
            Assert.True(field > 0);
            if (!_fields.TryGetValue(field, out var values))
                _fields.Add(field, values = []);

            if ((tag & 7) == 0)
            {
                var value = new byte[8];
                BinaryPrimitives.WriteUInt64LittleEndian(value, ReadVarint(ref payload));
                values.Add(value);
                continue;
            }

            var length = (tag & 7) switch
            {
                1 => 8,
                2 => checked((int)ReadVarint(ref payload)),
                5 => 4,
                _ => throw new InvalidDataException("Unexpected protobuf wire type.")
            };

            values.Add(payload[..length].ToArray());
            payload = payload[length..];
        }
    }

    internal IEnumerable<OtlpMessage> Children(int field)
        => _fields.TryGetValue(field, out var items) ? items.Select(item => new OtlpMessage(item)) : [];

    internal byte[] Value(int field) => Assert.Single(_fields[field]);

    internal string Text(int field) => Encoding.UTF8.GetString(Value(field));

    internal ulong UInt64(int field) => BinaryPrimitives.ReadUInt64LittleEndian(Value(field));

    internal string Attribute(int field, string key)
        => Assert.Single(Children(field).Single(pair => pair.Text(1) == key).Children(2)).Text(1);

    private static ulong ReadVarint(ref ReadOnlySpan<byte> payload)
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            var part = payload[0];
            payload = payload[1..];
            value |= (ulong)(part & 127) << shift;
            if ((part & 128) == 0)
                return value;
        }

        throw new InvalidDataException("Invalid protobuf varint.");
    }
}
