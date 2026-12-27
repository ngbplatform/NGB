using System.Net;

namespace NGB.OpenTelemetry.Http;

internal class ObservedJsonContent : HttpContent
{
    private readonly HttpContent _content;
    private readonly RequestBodyCapture _capture;

    public ObservedJsonContent(HttpContent content, RequestBodyCapture capture)
    {
        _content = content;
        _capture = capture;

        foreach (var header in content.Headers.NonValidated)
        {
            Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
    }

    protected override bool TryComputeLength(out long length)
    {
        var size = _content.Headers.ContentLength;
        length = size.GetValueOrDefault();
        return size.HasValue;
    }

    protected override void SerializeToStream(
        Stream stream,
        TransportContext? context,
        CancellationToken cancellationToken)
        => _content.CopyTo(new ObservingStream(stream, _capture), context, cancellationToken);

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        => SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override Task SerializeToStreamAsync(
        Stream stream,
        TransportContext? context,
        CancellationToken cancellationToken)
        => _content.CopyToAsync(new ObservingStream(stream, _capture), context, cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _content.Dispose();

        base.Dispose(disposing);
    }
}
