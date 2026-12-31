using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FluentAssertions;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using Moq;
using NGB.Communications.Delivery;
using NGB.Communications.Messages;
using NGB.Communications.Smtp;
using NGB.Communications.Smtp.Configuration;
using NGB.Communications.Storage;

namespace NGB.BackgroundJobs.Tests.Communications;

public sealed class SmtpTests
{
    [Theory]
    [InlineData(421, AttemptOutcome.ProviderUnavailable, "smtp_unavailable")]
    [InlineData(450, AttemptOutcome.TemporaryFailure, "smtp_temporary")]
    [InlineData(499, AttemptOutcome.TemporaryFailure, "smtp_temporary")]
    [InlineData(500, AttemptOutcome.PermanentFailure, "smtp_rejected")]
    [InlineData(530, AttemptOutcome.AuthenticationRequired, "smtp_authentication")]
    [InlineData(534, AttemptOutcome.AuthenticationRequired, "smtp_authentication")]
    [InlineData(535, AttemptOutcome.AuthenticationRequired, "smtp_authentication")]
    [InlineData(538, AttemptOutcome.AuthenticationRequired, "smtp_authentication")]
    [InlineData(599, AttemptOutcome.PermanentFailure, "smtp_rejected")]
    [InlineData(600, AttemptOutcome.Unknown, "smtp_unconfirmed")]
    public void Rejections_preserve_the_transport_outcome_and_safe_code(int reply, AttemptOutcome outcome, string code)
    {
        var result = SmtpEmailSender.ClassifyRejection((SmtpStatusCode)reply);

        result.Should().Be(new CommunicationAttempt(outcome, code));
    }

    [Theory]
    [InlineData(SmtpSecurity.StartTls)]
    [InlineData(SmtpSecurity.SslOnConnect)]
    public async Task Accepted_messages_use_one_secure_session_and_survive_failed_quit(SmtpSecurity security)
    {
        using var server = new Server(security);
        var run = server.RunAsync(250);
        await using (var sender = server.Sender())
        {
            (await sender.PrepareAsync(server.Token)).Should().BeNull();
            foreach (var number in new[] { 1, 2 })
            {
                (await sender.PrepareAsync(server.Token)).Should().BeNull();
                var result = await sender.SendAsync(Message(number), server.Token);
                result.Outcome.Should().Be(AttemptOutcome.Accepted);
            }
        }

        await run;
        server.Authentications.Should().Be(1);
        server.Messages.Should().HaveCount(2);
        foreach (var (index, message) in server.Messages.Index())
        {
            message.To.Mailboxes.Should().ContainSingle().Which.Address.Should().Be($"user{index + 1}@example.test");
            message.Subject.Should().Be("Предложение");
            message.TextBody!.Trim().Should().Be("Text");
            message.HtmlBody!.Trim().Should().Be("<p>Text</p>");
            message.ReplyTo.Mailboxes.Single().Address.Should().Be("reply@example.test");
            var file = message.Attachments.OfType<MimePart>().Single();
            file.FileName.Should().Be("Счёт.xlsx");
            using var content = new MemoryStream();
            await file.Content!.DecodeToAsync(content, server.Token);
            content.ToArray().Should().Equal(1, 2, 3);
        }
    }

    [Theory]
    [InlineData(450, AttemptOutcome.TemporaryFailure)]
    [InlineData(550, AttemptOutcome.PermanentFailure)]
    [InlineData(535, AttemptOutcome.AuthenticationRequired)]
    [InlineData(0, AttemptOutcome.Unknown)]
    [InlineData(421, AttemptOutcome.ProviderUnavailable)]
    [InlineData(454, AttemptOutcome.ProviderUnavailable)]
    [InlineData(530, AttemptOutcome.AuthenticationRequired)]
    [InlineData(534, AttemptOutcome.AuthenticationRequired)]
    [InlineData(538, AttemptOutcome.AuthenticationRequired)]
    public async Task Only_confirmed_rejections_allow_retry(int response, AttemptOutcome expected)
    {
        using var server = new Server(SmtpSecurity.StartTls);
        var run = server.RunAsync(response);
        await using var sender = server.Sender();
        var attempt = await sender.SendAsync(Message(1), server.Token);

        attempt.Outcome.Should().Be(expected);
        await run;
        server.Messages.Should().HaveCount(response is 454 or 535 ? 0 : 1);
    }

    [Fact]
    public async Task Mandatory_upgrade_rejects_plaintext_without_sending_credentials()
    {
        using var server = new Server(SmtpSecurity.StartTls);
        var run = server.RunAsync(250, advertiseTls: false);
        await using var sender = server.Sender();
        var attempt = await sender.PrepareAsync(server.Token);

        attempt!.Outcome.Should().Be(AttemptOutcome.ProviderUnavailable);
        await run;
        server.Authentications.Should().Be(0);
        server.Messages.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Late_acceptance_is_uncertain_even_with_a_longer_stream_timeout(bool advertiseSize)
    {
        using var server = new Server(SmtpSecurity.StartTls);
        var run = server.RunAsync(250, delayFinal: true, advertiseSize: advertiseSize);
        await using var sender = server.Sender();
        (await sender.PrepareAsync(server.Token)).Should().BeNull();

        var result = await sender.SendAsync(Message(1), server.Token);
        result.Outcome.Should().Be(AttemptOutcome.Unknown);
        run.IsCompleted.Should().BeFalse("the client must stop waiting before the delayed server response");
        await run;
        server.Messages.Should().ContainSingle();
    }

    [Fact]
    public async Task Initial_greeting_deadline_prevents_authentication_or_submission()
    {
        using var server = new Server(SmtpSecurity.StartTls);
        await using var sender = server.Sender(connectTimeout: 1);

        var result = await sender.PrepareAsync(server.Token);

        result!.Outcome.Should().Be(AttemptOutcome.ProviderUnavailable);
        server.Authentications.Should().Be(0);
        server.Messages.Should().BeEmpty();
    }

    [Fact]
    public async Task Anonymous_does_not_issue_authentication_even_when_offered()
    {
        using var server = new Server(SmtpSecurity.StartTls);
        var run = server.RunAsync(250);
        await using (var sender = server.Sender(anonymous: true))
        {
            var message = Message(1) with { Attachments = [], ReplyTo = null, Name = null, FromName = null };
            var attempt = await sender.SendAsync(message, server.Token);
            attempt.Outcome.Should().Be(AttemptOutcome.Accepted);
            (await sender.PrepareAsync(server.Token)).Should().BeNull();
        }

        await run;
        server.Authentications.Should().Be(0);
        server.Messages.Should().ContainSingle();
        server.Messages.Single().Attachments.Should().BeEmpty();
    }

    [Theory]
    [InlineData("missing", AttemptOutcome.PermanentFailure, "invalid_snapshot")]
    [InlineData("invalid-data", AttemptOutcome.PermanentFailure, "invalid_snapshot")]
    [InlineData("truncated", AttemptOutcome.PermanentFailure, "invalid_snapshot")]
    [InlineData("missing-snapshot", AttemptOutcome.PermanentFailure, "invalid_snapshot")]
    [InlineData("invalid-snapshot", AttemptOutcome.PermanentFailure, "invalid_snapshot")]
    [InlineData("invalid", AttemptOutcome.PermanentFailure, "invalid_snapshot")]
    [InlineData("unseekable", AttemptOutcome.PermanentFailure, "invalid_snapshot")]
    [InlineData("busy", AttemptOutcome.TemporaryFailure, "attachment_unavailable")]
    public async Task Failing_to_build_mime_closes_prior_files_without_connecting(
        string failure,
        AttemptOutcome expected,
        string reason)
    {
        var connections = 0;
        await using var sender = new SmtpEmailSender(new SmtpOptions(), () =>
        {
            connections++;
            throw new InvalidOperationException("No connection before MIME is ready.");
        });
        using var first = new MemoryStream([1, 2, 3]);
        using var second = new NonSeekableStream();
        var message = Message(1);
        var file = message.Attachments.Single() with { OpenReadAsync = _ => Task.FromResult<Stream>(first) };
        var rejected = file with
        {
            FileName = "unavailable.pdf",
            OpenReadAsync = _ => failure switch
            {
                "missing" => throw new FileNotFoundException(),
                "invalid-data" => throw new InvalidDataException(),
                "truncated" => throw new EndOfStreamException(),
                "missing-snapshot" => throw new CommunicationSnapshotNotFoundException(),
                "invalid-snapshot" => throw new InvalidCommunicationSnapshotException(),
                "invalid" => throw new FormatException(),
                "unseekable" => Task.FromResult<Stream>(second),
                _ => throw new IOException()
            }
        };

        var result = await sender.SendAsync(message with { Attachments = [file, rejected] }, default);

        result.Should().Be(new CommunicationAttempt(expected, reason));
        connections.Should().Be(0);
        first.CanRead.Should().BeFalse();
        if (failure == "unseekable")
            second.CanRead.Should().BeFalse();
    }

    private sealed class NonSeekableStream : MemoryStream
    {
        public override bool CanSeek => false;
    }

    [Fact]
    public async Task Only_safe_diagnostics_can_be_persisted()
    {
        await using var sender = new SmtpEmailSender(new());

        foreach (var code in new[]
        {
            SmtpReasonCodes.Unconfirmed, SmtpReasonCodes.Rejected, SmtpReasonCodes.Temporary,
            SmtpReasonCodes.Connect, SmtpReasonCodes.AuthenticationTemporary, SmtpReasonCodes.Unavailable
        })
        {
            sender.IsSafeCode(code).Should().BeTrue();
        }

        sender.IsSafeCode("server response").Should().BeFalse();
    }

    [Theory]
    [InlineData(530, AttemptOutcome.AuthenticationRequired)]
    [InlineData(421, AttemptOutcome.ProviderUnavailable)]
    [InlineData(null, AttemptOutcome.AuthenticationRequired)]
    public async Task Setup_failures_distinguish_credentials_from_connectivity(int? reply, AttemptOutcome outcome)
    {
        var client = new Mock<SmtpClient>();
        Exception error = reply.HasValue
            ? new SmtpCommandException(SmtpErrorCode.UnexpectedStatusCode, (SmtpStatusCode)reply.Value, "connection")
            : new ServiceNotAuthenticatedException("credentials");
        client.Setup(x => x.ConnectAsync("smtp.test", 587, SecureSocketOptions.StartTls, It.IsAny<CancellationToken>()))
            .ThrowsAsync(error);
        await using var sender = new SmtpEmailSender(new() { Host = "smtp.test" }, () => client.Object);

        var result = await sender.PrepareAsync(default);

        result!.Outcome.Should().Be(outcome);
    }

    [Fact]
    public async Task A_disconnected_prepared_session_cannot_transmit()
    {
        var client = new Mock<SmtpClient>();
        await using var sender = new SmtpEmailSender(new() { Anonymous = true }, () => client.Object);
        (await sender.PrepareAsync(default)).Should().BeNull();

        var result = await sender.SendAsync(Message(1), default);

        result.Should().Be(new CommunicationAttempt(AttemptOutcome.ProviderUnavailable, SmtpReasonCodes.Connect));
    }

    [Theory]
    [InlineData(true, false, AttemptOutcome.Accepted)]
    [InlineData(false, false, AttemptOutcome.Unknown)]
    [InlineData(false, true, AttemptOutcome.Unknown)]
    public async Task Acknowledgement_depends_on_recipients_even_when_cleanup_fails(
        bool accepted, bool rejected, AttemptOutcome outcome)
    {
        var client = new Mock<SmtpClient>();
        var recipient = new MailboxAddress("Recipient", "user1@example.test");
        client.SetupGet(x => x.IsConnected).Returns(true);
        client.Setup(x => x.SendAsync(It.IsAny<ISendRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ISendRequest, CancellationToken>((request, _) => request.TransferProgress!.Report(1))
            .ReturnsAsync(new SmtpSendResult(SmtpStatusCode.Ok, "ok", accepted ? [recipient] : [], rejected ? [recipient] : []));
        client.Setup(x => x.DisconnectAsync(true, It.IsAny<CancellationToken>())).ThrowsAsync(new IOException());

        var stream = new FailingCloseStream();
        var message = Message(1);
        var attachment = message.Attachments.Single() with { OpenReadAsync = _ => Task.FromResult<Stream>(stream) };
        attachment.Length.Should().Be(stream.Length);
        await using (var sender = new SmtpEmailSender(new() { Anonymous = true }, () => client.Object))
        {
            var result = await sender.SendAsync(message with { Attachments = [attachment] }, default);
            result.Outcome.Should().Be(outcome);
        }

        stream.CanRead.Should().BeFalse();
        client.Verify(x => x.DisconnectAsync(true, It.IsAny<CancellationToken>()), Times.Once);
    }

    private sealed class FailingCloseStream() : MemoryStream([1, 2, 3])
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
                throw new IOException("Close failed.");
        }
    }

    private static EmailMessage Message(int number)
        => new($"operation{number}@example.test", "sender@example.test", "Sender", "reply@example.test",
            $"user{number}@example.test", "Recipient", "Предложение", "Text", "<p>Text</p>",
            [new EmailAttachment("Счёт.xlsx", "application/octet-stream", 3,
                _ => Task.FromResult<Stream>(new MemoryStream([1, 2, 3])))]);

    private sealed class Server : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(15));
        private readonly SmtpSecurity _security;
        private readonly X509Certificate2 _certificate;

        public Server(SmtpSecurity security)
        {
            _security = security;
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            _certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
            _listener.Start();
        }

        public CancellationToken Token => _timeout.Token;
        public List<MimeMessage> Messages { get; } = [];
        public int Authentications { get; private set; }

        public SmtpEmailSender Sender(bool anonymous = false, int connectTimeout = 10)
        {
            var settings = new SmtpOptions
            {
                Host = "127.0.0.1",
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port,
                Security = _security,
                Username = anonymous ? null : "synthetic",
                Password = anonymous ? null : "fixture",
                Anonymous = anonymous,
                ConnectTimeoutSeconds = connectTimeout,
                StreamTimeoutSeconds = 10,
                FinalResponseTimeoutSeconds = 1
            };

            return new SmtpEmailSender(settings, () => new SmtpClient
            {
                ServerCertificateValidationCallback = (_, peer, _, errors) =>
                    errors is SslPolicyErrors.None or SslPolicyErrors.RemoteCertificateChainErrors
                    && _certificate.Equals(peer)
            });
        }

        public async Task RunAsync(int response, bool advertiseTls = true, bool delayFinal = false, bool advertiseSize = false)
        {
            using var socket = await _listener.AcceptTcpClientAsync(Token);
            await using var stream = socket.GetStream();
            if (_security == SmtpSecurity.StartTls)
            {
                using var hello = Reader(stream);
                await WriteAsync(stream, "220 localhost");
                (await hello.ReadLineAsync(Token)).Should().StartWith("EHLO ");
                if (!advertiseTls)
                {
                    await WriteAsync(stream, "250 localhost");
                    return;
                }

                await WriteAsync(stream, "250-localhost\r\n250 STARTTLS");
                (await hello.ReadLineAsync(Token)).Should().Be("STARTTLS");
                await WriteAsync(stream, "220 Ready");
            }

            await using var tls = new SslStream(stream);
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, Token);
            using var reader = Reader(tls);
            if (_security == SmtpSecurity.SslOnConnect)
                await WriteAsync(tls, "220 localhost");

            while (await reader.ReadLineAsync(Token) is { } command)
            {
                if (command.StartsWith("EHLO ", StringComparison.Ordinal))
                    await WriteAsync(tls, advertiseSize
                        ? "250-localhost\r\n250-SIZE 2000000\r\n250 AUTH PLAIN"
                        : "250-localhost\r\n250 AUTH PLAIN");
                else if (command.StartsWith("AUTH ", StringComparison.Ordinal))
                {
                    Authentications++;
                    await WriteAsync(tls, response is 454 or 535 ? $"{response} Denied" : "235 Authenticated");
                }
                else if (command == "DATA")
                {
                    await WriteAsync(tls, "354 Proceed");
                    var data = new StringBuilder();
                    while (await reader.ReadLineAsync(Token) is { } line && line != ".")
                    {
                        data.Append(line.StartsWith("..", StringComparison.Ordinal) ? line[1..] : line).Append("\r\n");
                    }

                    using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(data.ToString()));
                    Messages.Add(await MimeMessage.LoadAsync(bytes, Token));
                    if (delayFinal)
                        await Task.Delay(TimeSpan.FromSeconds(4), Token);

                    if (response == 0)
                        return;

                    try
                    {
                        await WriteAsync(tls, $"{response} Result");
                    }
                    catch (IOException) when (delayFinal)
                    {
                        return;
                    }

                    if (delayFinal)
                        return;
                }
                else if (command == "QUIT")
                    return;
                else
                    await WriteAsync(tls, "250 OK");
            }
        }

        private static StreamReader Reader(Stream stream) => new(stream, Encoding.UTF8, leaveOpen: true);

        private ValueTask WriteAsync(Stream stream, string line)
            => stream.WriteAsync(Encoding.ASCII.GetBytes(line + "\r\n"), Token);

        public void Dispose()
        {
            foreach (var message in Messages)
                message.Dispose();

            _certificate.Dispose();
            _listener.Dispose();
            _timeout.Dispose();
        }
    }
}
