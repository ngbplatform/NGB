using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using NGB.Communications.Delivery;
using NGB.Communications.Messages;
using NGB.Communications.Providers;
using NGB.Communications.Smtp.Configuration;
using NGB.Communications.Storage;

namespace NGB.Communications.Smtp;

internal sealed class SmtpEmailSender(SmtpOptions options)
    : IEmailSender, ICommunicationSession, ICommunicationDiagnosticCodes, IAsyncDisposable
{
    private const int ReplyClassDivisor = 100;
    private const int TemporaryFailureClass = 4;
    private const int PermanentFailureClass = 5;

    private static readonly TimeSpan DisconnectTimeout = TimeSpan.FromSeconds(3);

    private readonly Func<SmtpClient> _createClient = static () => new SmtpClient();

    private SmtpClient? _client;

    internal SmtpEmailSender(SmtpOptions options, Func<SmtpClient> createClient) : this(options)
    {
        _createClient = createClient;
    }

    public bool IsSafeCode(string code) => code is SmtpReasonCodes.Unconfirmed
        or SmtpReasonCodes.Rejected
        or SmtpReasonCodes.Temporary
        or SmtpReasonCodes.Connect
        or SmtpReasonCodes.AuthenticationTemporary
        or SmtpReasonCodes.Unavailable;

    public async Task<CommunicationAttempt?> PrepareAsync(CancellationToken ct)
    {
        if (_client?.IsConnected == true && (options.Anonymous || _client.IsAuthenticated))
            return null;

        Discard();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(options.ConnectTimeoutSeconds));
        _client = _createClient();
        _client.Timeout = TimeoutMilliseconds(options.ConnectTimeoutSeconds);

        try
        {
            var security = options.Security == SmtpSecurity.StartTls
                ? SecureSocketOptions.StartTls
                : SecureSocketOptions.SslOnConnect;

            await _client.ConnectAsync(options.Host!, options.Port, security, deadline.Token);

            if (!options.Anonymous)
                await _client.AuthenticateAsync(options.Username!, options.Password!, deadline.Token);

            _client.Timeout = TimeoutMilliseconds(options.StreamTimeoutSeconds);

            return null;
        }
        catch (Exception error)
        {
            Discard();

            return error switch
            {
                AuthenticationException { InnerException: SmtpCommandException { StatusCode: SmtpStatusCode.TemporaryAuthenticationFailure } }
                    => new(AttemptOutcome.ProviderUnavailable, SmtpReasonCodes.AuthenticationTemporary),
                AuthenticationException or ServiceNotAuthenticatedException
                    => new(AttemptOutcome.AuthenticationRequired, SmtpReasonCodes.Authentication),
                SmtpCommandException command when RequiresAuthentication(command.StatusCode)
                    => new(AttemptOutcome.AuthenticationRequired, SmtpReasonCodes.Authentication),
                _ => new(AttemptOutcome.ProviderUnavailable, SmtpReasonCodes.Connect)
            };
        }
    }

    public async Task<CommunicationAttempt> SendAsync(EmailMessage message, CancellationToken ct)
    {
        var transmitting = false;
        MimeMessage? mime = null;

        try
        {
            mime = await CreateMessageAsync(message, ct);

            if (_client is null)
            {
                var failure = await PrepareAsync(ct);
                if (failure is not null)
                    return failure;
            }
            else if (!_client.IsConnected)
            {
                Discard();

                return new CommunicationAttempt(AttemptOutcome.ProviderUnavailable, SmtpReasonCodes.Connect);
            }

            ct.ThrowIfCancellationRequested();

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(options.StreamTimeoutSeconds));
            var progress = new TransferProgress(options, deadline);
            transmitting = true;
            var result = await _client!.SendAsync(mime, deadline.Token, progress);
            if (result.RejectedRecipients.Count != 0 || result.AcceptedRecipients.Count != 1)
                return new CommunicationAttempt(AttemptOutcome.Unknown, SmtpReasonCodes.Unconfirmed);

            return new CommunicationAttempt(AttemptOutcome.Accepted, SmtpReasonCodes.Accepted);
        }
        catch (SmtpCommandException error)
        {
            Discard();

            return ClassifyRejection(error.StatusCode);
        }
        catch (Exception error)
        {
            Discard();

            if (error is ServiceNotAuthenticatedException)
                return new CommunicationAttempt(AttemptOutcome.AuthenticationRequired, SmtpReasonCodes.Authentication);

            if (transmitting)
                return new CommunicationAttempt(AttemptOutcome.Unknown, SmtpReasonCodes.Unconfirmed);

            return error is FormatException or ArgumentException || CommunicationSnapshotErrors.IsPermanent(error)
                ? new CommunicationAttempt(AttemptOutcome.PermanentFailure, DeliveryReasonCodes.InvalidSnapshot)
                : new CommunicationAttempt(AttemptOutcome.TemporaryFailure, DeliveryReasonCodes.AttachmentUnavailable);
        }
        finally
        {
            try
            {
                mime?.Dispose();
            }
            catch
            {
                // A failed stream close cannot change an SMTP acknowledgement.
            }
        }
    }

    private static int TimeoutMilliseconds(int seconds)
        => checked((int)(seconds * TimeSpan.MillisecondsPerSecond));

    private static bool RequiresAuthentication(SmtpStatusCode status)
        => status is SmtpStatusCode.AuthenticationRequired
            or SmtpStatusCode.AuthenticationMechanismTooWeak
            or SmtpStatusCode.AuthenticationInvalidCredentials
            or SmtpStatusCode.EncryptionRequiredForAuthenticationMechanism;

    internal static CommunicationAttempt ClassifyRejection(SmtpStatusCode status)
    {
        if (RequiresAuthentication(status))
            return new(AttemptOutcome.AuthenticationRequired, SmtpReasonCodes.Authentication);

        if (status == SmtpStatusCode.ServiceNotAvailable)
            return new(AttemptOutcome.ProviderUnavailable, SmtpReasonCodes.Unavailable);

        // SMTP classifies negative replies by the first digit of the three-digit reply code.
        return ((int)status / ReplyClassDivisor) switch
        {
            TemporaryFailureClass => new(AttemptOutcome.TemporaryFailure, SmtpReasonCodes.Temporary),
            PermanentFailureClass => new(AttemptOutcome.PermanentFailure, SmtpReasonCodes.Rejected),
            _ => new(AttemptOutcome.Unknown, SmtpReasonCodes.Unconfirmed)
        };
    }

    private static async Task<MimeMessage> CreateMessageAsync(EmailMessage message, CancellationToken ct)
    {
        var mime = new MimeMessage();

        try
        {
            mime.MessageId = message.MessageId;
            mime.Subject = message.Subject;
            mime.From.Add(new MailboxAddress(message.FromName ?? "", message.FromAddress));
            mime.To.Add(new MailboxAddress(message.Name ?? "", message.Address));

            if (message.ReplyTo is not null)
                mime.ReplyTo.Add(new MailboxAddress("", message.ReplyTo));

            var alternatives = new MultipartAlternative
            {
                new TextPart("plain") { Text = message.Text },
                new TextPart("html") { Text = message.Html }
            };

            mime.Body = alternatives;

            if (message.Attachments.Count == 0)
                return mime;

            var mixed = new Multipart("mixed") { alternatives };
            mime.Body = mixed;

            foreach (var file in message.Attachments)
            {
                var part = new MimePart(ContentType.Parse(file.ContentType))
                {
                    ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
                    ContentTransferEncoding = ContentEncoding.Base64,
                    FileName = file.FileName
                };

                mixed.Add(part);
                var stream = await file.OpenReadAsync(ct);

                try
                {
                    part.Content = new MimeContent(stream);
                }
                catch
                {
                    await stream.DisposeAsync();
                    throw;
                }
            }

            return mime;
        }
        catch
        {
            mime.Dispose();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_client?.IsConnected == true)
            {
                using var deadline = new CancellationTokenSource(DisconnectTimeout);
                await _client.DisconnectAsync(true, deadline.Token);
            }
        }
        catch
        {
            // A failed QUIT has no bearing on the outcome of a completed submission.
        }
        finally
        {
            Discard();
        }
    }

    private void Discard()
    {
        _client?.Dispose();
        _client = null;
    }

    private sealed class TransferProgress(SmtpOptions settings, CancellationTokenSource deadline) : ITransferProgress
    {
        public void Report(long bytesTransferred, long totalSize)
            => deadline.CancelAfter(TimeSpan.FromSeconds(bytesTransferred >= totalSize
                ? settings.FinalResponseTimeoutSeconds
                : settings.StreamTimeoutSeconds));

        public void Report(long bytesTransferred)
            => deadline.CancelAfter(TimeSpan.FromSeconds(settings.StreamTimeoutSeconds));
    }
}
