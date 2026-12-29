using System.Net;
using System.Net.Sockets;
using NGB.Testing.Minio;

namespace NGB.PropertyManagement.Api.IntegrationTests.Communications;

/// <summary>Keep the client address stable when Docker reassigns the published MinIO port on restart.</summary>
public sealed class MinioTestEndpoint : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _forwarders;
    private readonly Lock _gate = new();
    private readonly HashSet<TcpClient> _connections = [];
    private Uri? _upstream;
    private int _rejected;

    public MinioTestEndpoint(MinioIntegrationFixture storage)
    {
        Connect(storage);
        _listener.Start();
        Endpoint = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
        _forwarders = Task.WhenAll(Enumerable.Range(0, 16).Select(_ => ForwardAsync(_stop.Token)));
    }

    public string Endpoint { get; }
    public int RejectedConnections => Volatile.Read(ref _rejected);

    public void Connect(MinioIntegrationFixture storage)
    {
        lock (_gate)
            _upstream = new Uri(storage.Endpoint);
    }

    public void Disconnect()
    {
        lock (_gate)
        {
            _upstream = null;
            foreach (var socket in _connections)
                socket.Close();
        }
    }

    private async Task ForwardAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(ct);
                Uri endpoint;
                lock (_gate)
                {
                    if (_upstream is null)
                    {
                        Interlocked.Increment(ref _rejected);
                        continue;
                    }

                    endpoint = _upstream;
                    _connections.Add(client);
                }

                try
                {
                    using var remote = new TcpClient();
                    await remote.ConnectAsync(endpoint.Host, endpoint.Port, ct);
                    using var incoming = client.GetStream();
                    using var outgoing = remote.GetStream();
                    using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var send = incoming.CopyToAsync(outgoing, lifetime.Token);
                    var receive = outgoing.CopyToAsync(incoming, lifetime.Token);
                    await Task.WhenAny(send, receive);
                    await lifetime.CancelAsync();
                    await Task.WhenAll(send, receive);
                }
                finally
                {
                    lock (_gate)
                        _connections.Remove(client);
                }
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
            {
                // Both ends are closed on the injected outage or on a normal HTTP disconnect.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Dispose();
        await _forwarders;
        _stop.Dispose();
    }
}
