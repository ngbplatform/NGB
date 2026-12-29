using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MailKit.Net.Smtp;
using MimeKit;
using NGB.Communications.Providers;
using NGB.Communications.Smtp.Configuration;

namespace NGB.Testing.Communications;

/// <summary>Loopback-only STARTTLS sink. No forwarding or system trust store changes.</summary>
public sealed class CommunicationSmtpFixture : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly X509Certificate2 _certificate;
    private readonly Task _sessions;
    private readonly bool _capture;
    private int _connections;
    private int _rejected;
    private int _accepted;

    public CommunicationSmtpFixture(bool capture = true)
    {
        _capture = capture;
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        _certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        _listener.Start();
        _sessions = Task.WhenAll(Enumerable.Range(0, 16).Select(_ => ListenAsync(_stop.Token)));
    }

    public ConcurrentQueue<(string Envelope, MimeMessage Message)> Messages { get; } = new();
    public int Connections => Volatile.Read(ref _connections);
    public int Accepted => Volatile.Read(ref _accepted);
    public int Rejected => Volatile.Read(ref _rejected);
    public volatile bool Offline;
    public volatile bool TemporaryFailure;
    public int LatencyMilliseconds { get; set; }
    public Action<string, string>? OnAccepted { get; init; }

    public IEmailSender CreateSender()
    {
        var options = new SmtpOptions
        {
            Host = "127.0.0.1",
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port,
            Security = SmtpSecurity.StartTls,
            Anonymous = true,
            ConnectTimeoutSeconds = 5,
            StreamTimeoutSeconds = 30,
            FinalResponseTimeoutSeconds = 10
        };

        // The package-only CRM consumer must use the same adapter as Jobs. Keep the test
        // client factory private to this fixture instead of exposing a TLS bypass in DI.
        var type = typeof(SmtpOptions).Assembly.GetType("NGB.Communications.Smtp.SmtpEmailSender", throwOnError: true)!;
        Func<SmtpClient> client = () => new SmtpClient
        {
            ServerCertificateValidationCallback = (_, peer, _, errors) =>
                errors is SslPolicyErrors.None or SslPolicyErrors.RemoteCertificateChainErrors && _certificate.Equals(peer)
        };
        return (IEmailSender)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: [options, client], culture: null)!;
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var socket = await _listener.AcceptTcpClientAsync(ct);
                Interlocked.Increment(ref _connections);
                socket.NoDelay = true;
                if (!Offline)
                    await ReceiveAsync(socket.GetStream(), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (IOException)
            {
                // A worker can close the connection while a failure is being injected.
            }
        }
    }

    private async Task ReceiveAsync(NetworkStream stream, CancellationToken ct)
    {
        using (var plain = Reader(stream))
        {
            await ReplyAsync(stream, "220 localhost", ct);
            if (await plain.ReadLineAsync(ct) is not { } hello || !hello.StartsWith("EHLO ", StringComparison.Ordinal))
                throw new InvalidDataException("Expected SMTP greeting.");

            await ReplyAsync(stream, "250-localhost\r\n250 STARTTLS", ct);
            if (await plain.ReadLineAsync(ct) != "STARTTLS")
                throw new InvalidDataException("Expected STARTTLS.");

            await ReplyAsync(stream, "220 Ready", ct);
        }

        await using var tls = new SslStream(stream);
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, ct);
        using var reader = Reader(tls);
        string? recipient = null;
        while (await reader.ReadLineAsync(ct) is { } command)
        {
            if (command.StartsWith("RCPT TO:", StringComparison.Ordinal))
            {
                if (recipient is not null)
                    throw new InvalidDataException("More than one recipient in an envelope.");

                recipient = command["RCPT TO:".Length..].Trim().Trim('<', '>');
            }
            else if (command == "DATA")
            {
                if (recipient is null)
                    throw new InvalidDataException("Missing envelope recipient.");

                await ReplyAsync(tls, "354 Send message", ct);
                var address = recipient;
                var messageId = await ReadDataAsync(reader, address, ct);
                recipient = null;
                if (LatencyMilliseconds > 0)
                    await Task.Delay(LatencyMilliseconds, ct);

                if (TemporaryFailure || Offline)
                {
                    Interlocked.Increment(ref _rejected);
                    await ReplyAsync(tls, "450 Try later", ct);
                    continue;
                }

                OnAccepted?.Invoke(messageId, address);
                Interlocked.Increment(ref _accepted);
            }
            else if (command == "QUIT")
            {
                await ReplyAsync(tls, "221 Bye", ct);
                return;
            }

            await ReplyAsync(tls, "250 OK", ct);
        }
    }

    private async Task<string> ReadDataAsync(StreamReader reader, string recipient, CancellationToken ct)
    {
        using var data = new MemoryStream();
        var headers = true;
        while (true)
        {
            var line = await reader.ReadLineAsync(ct) ?? throw new EndOfStreamException();
            if (line == ".")
                break;

            if (headers || _capture)
            {
                if (line.StartsWith("..", StringComparison.Ordinal))
                    line = line[1..];

                data.Write(Encoding.UTF8.GetBytes(line + "\r\n"));
                if (data.Length > 24 * 1024 * 1024)
                    throw new InvalidDataException("Unexpected message size.");
            }

            if (line.Length == 0)
                headers = false;
        }

        data.Position = 0;
        if (_capture)
        {
            var message = await MimeMessage.LoadAsync(data, ct);
            Messages.Enqueue((recipient, message));
            return message.MessageId ?? throw new InvalidDataException("Missing message ID.");
        }

        var fields = await HeaderList.LoadAsync(data, ct);
        return (fields[HeaderId.MessageId] ?? throw new InvalidDataException("Missing message ID.")).Trim('<', '>');
    }

    private static StreamReader Reader(Stream stream) => new(stream, Encoding.UTF8, leaveOpen: true);

    private static ValueTask ReplyAsync(Stream stream, string value, CancellationToken ct)
        => stream.WriteAsync(Encoding.ASCII.GetBytes(value + "\r\n"), ct);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try
        {
            await _sessions;
        }
        finally
        {
            _listener.Dispose();
            _stop.Dispose();
            _certificate.Dispose();
            foreach (var delivery in Messages)
                delivery.Message.Dispose();
        }
    }
}
