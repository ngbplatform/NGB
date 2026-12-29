using FluentAssertions;
using NGB.Runtime.Communications;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.Runtime.Tests.Communications;

public sealed class BoundedWorkbookTests
{
    [Fact]
    public async Task Writes_at_the_bound_succeed_and_rewrites_do_not_consume_the_limit_twice()
    {
        await using var stream = new BoundedWorkbookStream(5);

        stream.WriteByte(1);
        stream.Write([0, 2], 1, 1);
        stream.Write(new ReadOnlySpan<byte>([3]));
        await stream.WriteAsync(new byte[] { 4 }.AsMemory());
        await stream.WriteAsync([0, 5], 1, 1, default);

        stream.ToArray().Should().Equal(1, 2, 3, 4, 5);
        stream.Position = 3;
        stream.Write([6, 7], 0, 2);
        stream.SetLength(4);
        stream.ToArray().Should().Equal(1, 2, 3, 6);
    }

    [Fact]
    public async Task Overflows_never_extend_or_partially_modify_the_workbook()
    {
        await using var stream = new BoundedWorkbookStream(3);
        stream.SetLength(3);
        stream.Position = 2;
        var data = new byte[] { 1, 2 };

        var extend = () => stream.SetLength(4);
        var write = () => stream.Write(data, 0, 2);
        var span = () => stream.Write(data.AsSpan());
        var memory = async () => await stream.WriteAsync(data.AsMemory());
        var array = () => stream.WriteAsync(data, 0, 2, default);

        extend.Should().Throw<NgbArgumentInvalidException>();
        write.Should().Throw<NgbArgumentInvalidException>();
        span.Should().Throw<NgbArgumentInvalidException>();
        await memory.Should().ThrowAsync<NgbArgumentInvalidException>();
        await array.Should().ThrowAsync<NgbArgumentInvalidException>();
        stream.Position.Should().Be(2);
        stream.Position = 3;
        var append = () => stream.WriteByte(1);
        append.Should().Throw<NgbArgumentInvalidException>();
        stream.ToArray().Should().Equal(0, 0, 0);
    }
}
