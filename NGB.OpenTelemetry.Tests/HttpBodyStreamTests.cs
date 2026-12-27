using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using NGB.OpenTelemetry.Http;
using Xunit;

namespace NGB.OpenTelemetry.Tests;

public sealed class HttpBodyStreamTests
{
    [Fact]
    public async Task Legacy_serializer_overload_forwards_content_and_respects_disposal_ownership()
    {
        var capture = new RequestBodyCapture(64, null);
        var inner = new StringContent("{}", Encoding.UTF8, "application/json");
        using var content = new ContentProbe(inner, capture);
        using var sent = new MemoryStream();
        await content.SerializeAsync(sent);
        capture.ReadJson().Should().Be("{}");

        content.ReleaseUnmanagedResources();
        (await inner.ReadAsStringAsync()).Should().Be("{}");
        content.Dispose();
        var read = () => inner.ReadAsStringAsync();
        await read.Should().ThrowAsync<ObjectDisposedException>();
    }

    private sealed class ContentProbe(HttpContent content, RequestBodyCapture capture)
        : ObservedJsonContent(content, capture)
    {
        public Task SerializeAsync(Stream stream) => SerializeToStreamAsync(stream, null);
        public void ReleaseUnmanagedResources() => Dispose(false);
    }

    [Fact]
    public async Task Reading_the_body_observes_only_consumed_bytes_and_preserves_stream_behavior()
    {
        var capture = new RequestBodyCapture(16, 7);
        using var inner = new MemoryStream("""{"x":1}"""u8.ToArray());
        using var stream = new ObservingStream(inner, capture);
        stream.CanRead.Should().BeTrue();
        stream.CanSeek.Should().BeTrue();
        stream.Length.Should().Be(7);
        stream.Seek(2, SeekOrigin.Begin).Should().Be(2);
        stream.Position = 0;
        var bytes = new byte[7];
        stream.Read(bytes, 0, 2).Should().Be(2);
        stream.Position.Should().Be(2);
        (await stream.ReadAsync(bytes, 2, 5, CancellationToken.None)).Should().Be(5);

        capture.ReadJson().Should().Be(Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public async Task Writing_the_body_preserves_offsets_flushes_and_cancellation()
    {
        var capture = new RequestBodyCapture(16, null);
        using var inner = new MemoryStream();
        using var stream = new ObservingStream(inner, capture);
        stream.CanWrite.Should().BeTrue();
        stream.SetLength(0);
        var bytes = "x[1,2]x"u8.ToArray();
        stream.Write(bytes, 1, 2);
        stream.Flush();
        await stream.WriteAsync(bytes, 3, 3, CancellationToken.None);
        await stream.FlushAsync(CancellationToken.None);
        var write = () => stream.WriteAsync(bytes.AsMemory(), new CancellationToken(true)).AsTask();
        await write.Should().ThrowAsync<OperationCanceledException>();

        capture.ReadJson().Should().Be("[1,2]");
        Encoding.UTF8.GetString(inner.ToArray()).Should().Be("[1,2]");
    }

    [Fact]
    public void Synchronous_client_preserves_content_headers_length_and_exact_bytes()
    {
        var settings = new ConfigurationManager { ["Observability:Enabled"] = "true" };
        var enrichment = new HttpTraceEnrichment(ObservabilityOptions.Read(settings, "test", true)!);
        using var activity = new Activity("send");
        using var request = new HttpRequestMessage(HttpMethod.Patch, "https://test.invalid/items/1");
        const string json = """{"name":"item"}""";
        request.Content = new StringContent(json, Encoding.UTF8, "application/merge-patch+json");
        request.Content.Headers.Add("X-Test", "test");
        enrichment.ClientRequest(activity, request);

        using var sent = new MemoryStream();
        request.Content.Headers.ContentType!.MediaType.Should().Be("application/merge-patch+json");
        request.Content.Headers.GetValues("X-Test").Should().ContainSingle().Which.Should().Be("test");
        request.Content.Headers.ContentLength.Should().Be(json.Length);
        request.Content.CopyTo(sent, null, CancellationToken.None);
        Encoding.UTF8.GetString(sent.ToArray()).Should().Be(json);

        HttpSpanDetails.From(activity)!.Export(activity);
        activity.GetTagItem("ngb.http.request.body").Should().Be(json);
    }

    [Fact]
    public async Task Json_content_retains_unknown_length_and_is_serialized_only_when_sent()
    {
        var capture = new RequestBodyCapture(64, null);
        using var content = new ObservedJsonContent(JsonContent.Create(new { number = 12 }), capture);
        content.Headers.ContentLength.Should().BeNull();
        capture.Length.Should().Be(0);

        using var sent = new MemoryStream();
        await content.CopyToAsync(sent);
        capture.ReadJson().Should().Be("""{"number":12}""");
    }
}
