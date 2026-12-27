using System.Diagnostics.Metrics;
using System.Net.Http.Headers;
using OpenTelemetry.Exporter;

namespace NGB.OpenTelemetry.Http;

/// <summary>
/// Share one private meter across OTLP clients so export requests do not count as
/// application traffic on System.Net.Http. The SDK owns the individual clients.
/// </summary>
internal sealed class ExportTransport : Meter, IMeterFactory
{
    private static readonly ExportTransport Instance = new();

    private ExportTransport() : base("NGB.OTLP.Transport")
    {
    }

    public static HttpClient CreateClient(ExportMonitor.Signal signal, OtlpExportProtocol protocol,
        int maxResponseBytes, Func<HttpClient>? certificateClient)
    {
        HttpMessageHandler handler = certificateClient is null
            ? new HttpClientHandler
                {
                    MeterFactory = Instance,
                    AllowAutoRedirect = false,
                    UseCookies = false
                }
            : new CertificateTransport(certificateClient());

        var grpc = protocol == OtlpExportProtocol.Grpc;

        return new HttpClient(new AcknowledgementHandler(handler, signal, grpc, maxResponseBytes))
        {
            Timeout = ObservabilityDefaults.ExportTimeout,
            MaxResponseContentBufferSize = maxResponseBytes
        };
    }

    Meter IMeterFactory.Create(MeterOptions options) => this;

    // SDK 1.22 reports transport success for partial acknowledgements. Observe the count
    // without changing the response, retrying a partially accepted batch or logging its body.
    private sealed class AcknowledgementHandler(
        HttpMessageHandler inner,
        ExportMonitor.Signal signal,
        bool grpc,
        int maxResponseBytes)
        : DelegatingHandler(inner)
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
            => SendAsync(request, cancellationToken).GetAwaiter().GetResult();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

            try
            {
                if (response.IsSuccessStatusCode && response.Content.Headers.ContentLength != 0)
                {
                    await response.Content.LoadIntoBufferAsync(maxResponseBytes, cancellationToken).ConfigureAwait(false);

                    if (!grpc || Succeeded(response.TrailingHeaders) || Succeeded(response.Headers))
                    {
                        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                        signal.Reject(OtlpAcknowledgement.Rejected(bytes, grpc));
                    }
                }

                return response;
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }

        private static bool Succeeded(HttpHeaders headers)
            => headers.TryGetValues("grpc-status", out var values) && values.First() == "0";
    }

    // The SDK exposes a client, not its certificate handler. Forward the original content
    // through a fresh request envelope so the exporter retains ownership for any retries.
    private sealed class CertificateTransport(HttpClient client) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            using var copy = new HttpRequestMessage(request.Method, request.RequestUri)
            {
                Version = request.Version,
                VersionPolicy = request.VersionPolicy,
                Content = request.Content
            };

            foreach (var header in request.Headers.NonValidated)
                copy.Headers.TryAddWithoutValidation(header.Key, header.Value);

            try
            {
                return await client
                    .SendAsync(copy, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                copy.Content = null;
            }
        }

        protected override void Dispose(bool disposing)
        {
            client.Dispose();
            base.Dispose(disposing);
        }
    }
}
