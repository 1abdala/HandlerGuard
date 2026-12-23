using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace HandlerGuard.Infrastructure.Email;

public sealed record EmailMessage(string Subject, string Body);

/// <summary><paramref name="Error"/> is a fixed description: server replies can echo addresses or credentials.</summary>
public sealed record EmailResult(bool Sent, string? Error = null);

public interface IEmailSender
{
    bool IsConfigured { get; }

    /// <summary>Never throws for delivery problems.</summary>
    Task<EmailResult> SendAsync(EmailMessage message, CancellationToken ct);
}

public sealed class SmtpEmailSender : IEmailSender
{
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(8)];

    private readonly EmailOptions _options;
    private readonly ILogger<SmtpEmailSender> _logger;

    public SmtpEmailSender(IOptions<EmailOptions> options, ILogger<SmtpEmailSender> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public bool IsConfigured => _options.IsConfigured;

    public async Task<EmailResult> SendAsync(EmailMessage message, CancellationToken ct)
    {
        if (!IsConfigured)
        {
            return new EmailResult(false, "Email is not set up.");
        }

        if (_options.WouldSendPasswordInClear)
        {
            return new EmailResult(false, "Refused: this would send the password without encryption. Use StartTls or Ssl.");
        }

        for (var attempt = 0; ; attempt++)
        {
            var (error, retry, detail) = await TrySendAsync(message, ct).ConfigureAwait(false);
            if (error is null)
            {
                _logger.LogInformation("Incident email sent");
                return new EmailResult(true);
            }

            // The exception itself is never logged: its text can contain what the server echoed.
            _logger.LogWarning("Incident email attempt {Attempt} failed: {Error} {Detail}", attempt + 1, error, detail);
            if (!retry || attempt >= RetryDelays.Length)
            {
                return new EmailResult(false, error);
            }

            await Task.Delay(RetryDelays[attempt], ct).ConfigureAwait(false);
        }
    }

    private async Task<(string? Error, bool Retry, string? Detail)> TrySendAsync(EmailMessage message, CancellationToken ct)
    {
        var step = EmailStep.Prepare;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 1, 120)));
        try
        {
            using var mail = new MimeMessage();
            mail.From.Add(MailboxAddress.Parse(_options.From!));
            mail.To.AddRange(InternetAddressList.Parse(_options.To!));
            mail.Subject = message.Subject;
            mail.Body = new TextPart("plain") { Text = message.Body };

            using var client = new SmtpClient();
            step = EmailStep.Connect;
            await client.ConnectAsync(_options.Host!, _options.Port, Socket(_options.Security), timeout.Token).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(_options.Username))
            {
                step = EmailStep.Login;
                await client.AuthenticateAsync(_options.Username, _options.Password ?? string.Empty, timeout.Token).ConfigureAwait(false);
            }

            step = EmailStep.Send;
            await client.SendAsync(mail, timeout.Token).ConfigureAwait(false);
            try
            {
                await client.DisconnectAsync(true, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ProtocolException or SocketException or OperationCanceledException)
            {
                // The server already accepted the message; retrying because of an untidy goodbye would send it twice.
            }

            return (null, false, null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            var (error, retry) = ex switch
            {
                OperationCanceledException => ("The mail server did not answer in time.", true),
                AuthenticationException => ("The mail server rejected the username or password.", false),
                SslHandshakeException => ("A secure connection to the mail server could not be made.", false),
                ParseException => ("The From or To address is not valid.", false),
                NotSupportedException => ("The mail server does not support the selected security or sign-in.", false),
                SmtpCommandException c => ($"The mail server refused the message (code {(int)c.StatusCode}).", (int)c.StatusCode is >= 400 and < 500),
                SocketException or IOException or ProtocolException when step == EmailStep.Login => ("The mail server closed the connection during login.", true),
                SocketException or IOException or ProtocolException when step == EmailStep.Send => ("The mail server closed the connection while the message was being sent.", true),
                SocketException or IOException or ProtocolException => ("The mail server could not be reached.", true),
                _ => ($"Sending failed ({ex.GetType().Name}).", false),
            };
            return (error, retry, $"[server {_options.Host}:{_options.Port}, {_options.Security}, step {step}] {EmailFailure.Describe(ex, step)}");
        }
    }

    private static SecureSocketOptions Socket(EmailSecurity security) => security switch
    {
        EmailSecurity.Ssl => SecureSocketOptions.SslOnConnect,
        EmailSecurity.None => SecureSocketOptions.None,
        _ => SecureSocketOptions.StartTls,
    };
}
