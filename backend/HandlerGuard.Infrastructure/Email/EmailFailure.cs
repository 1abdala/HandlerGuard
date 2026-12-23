using System.Net.Sockets;
using System.Text.RegularExpressions;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace HandlerGuard.Infrastructure.Email;

internal enum EmailStep
{
    Prepare,

    /// <summary>TCP connection, STARTTLS and the certificate check.</summary>
    Connect,
    Login,
    Send,
}

/// <summary>Turns a mail exception into text that is safe to log.</summary>
internal static partial class EmailFailure
{
    /// <summary>
    /// The exception and its causes. Until the login nothing secret has been sent, so messages are included. After that, server
    /// replies could echo the login or addresses, so only types, codes and this computer's own network errors are shown.
    /// </summary>
    public static string Describe(Exception ex, EmailStep step)
    {
        var parts = new List<string>();
        for (var e = ex; e is not null && parts.Count < 6; e = e.InnerException)
        {
            var part = e.GetType().Name;
            part += e switch
            {
                SocketException s => $" [{s.SocketErrorCode}]",
                SmtpCommandException c => $" [{(int)c.StatusCode}{Enhanced(c.Message)}]",
                AuthenticationException a => Codes(a.Message),
                SslHandshakeException { ServerCertificate: { } cert } => $" [certificate issued by: {cert.Issuer}]",
                _ => string.Empty,
            };
            if (step == EmailStep.Connect || e is SocketException or IOException)
            {
                part += $": {Spaces().Replace(e.Message, " ").Trim()}";
            }

            parts.Add(part);
        }

        return string.Join(" <- ", parts);
    }

    private static string Enhanced(string text) => EnhancedCode().Match(text) is { Success: true } m ? $" {m.Value}" : string.Empty;

    private static string Codes(string text) => ReplyCode().Match(text) is { Success: true } m ? $" [{m.Groups[1].Value}{Enhanced(text)}]" : string.Empty;

    [GeneratedRegex(@"\b[245]\.\d{1,2}\.\d{1,2}\b")]
    private static partial Regex EnhancedCode();

    [GeneratedRegex(@"^\s*([245]\d\d)\b")]
    private static partial Regex ReplyCode();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
