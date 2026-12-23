using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using HandlerGuard.Infrastructure.Email;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static HandlerGuard.Tests.Monitoring.IncidentTestKit;

namespace HandlerGuard.Tests.Monitoring;

/// <summary>The log names the real cause of a failed email, without the password, the addresses or the server's replies.</summary>
public class EmailFailureTests
{
    [Fact]
    public async Task A_connection_closed_during_login_is_not_reported_as_unreachable()
    {
        await using var smtp = new FakeSmtpServer { DropOnLogin = true };
        var (result, log) = await SendAsync(smtp.Port, EmailSecurity.None);

        Assert.Equal("The mail server closed the connection during login.", result.Error);
        Assert.Contains("step Login", log);
        Assert.Contains("SmtpProtocolException", log);
    }

    [Fact]
    public async Task A_rejected_login_shows_the_reply_code_only()
    {
        await using var smtp = new FakeSmtpServer { RefuseLogin = true };
        var (result, log) = await SendAsync(smtp.Port, EmailSecurity.None);

        Assert.Contains("rejected the username or password", result.Error);
        Assert.Contains("AuthenticationException", log);
        Assert.Contains("535", log);
        Assert.DoesNotContain("bad credentials", log);
    }

    [Fact]
    public async Task An_unreachable_server_shows_the_network_error()
    {
        var (result, log) = await SendAsync(9, EmailSecurity.None);

        Assert.Equal("The mail server could not be reached.", result.Error);
        Assert.Contains("SocketException [ConnectionRefused]", log);
    }

    [Fact]
    public async Task An_untrusted_certificate_is_refused_and_its_issuer_is_shown()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Intercepting Proxy", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var temporary = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(temporary.Export(X509ContentType.Pfx), null);
        await using var smtp = new FakeSmtpServer { Certificate = certificate };
        var (result, log) = await SendAsync(smtp.Port, EmailSecurity.StartTls);

        Assert.False(result.Sent);
        Assert.Contains("secure connection", result.Error);
        Assert.Contains("SslHandshakeException [certificate issued by: CN=Intercepting Proxy", log);
        Assert.Empty(smtp.Messages);
    }

    private static async Task<(EmailResult Result, string Log)> SendAsync(int port, EmailSecurity security)
    {
        using var log = new LogCapture();
        using var factory = LoggerFactory.Create(b => b.AddProvider(log));
        var options = new EmailOptions { Host = "127.0.0.1", Port = port, Security = security, Username = "user@example.test", Password = Password, From = "handlerguard@example.test", To = "owner@example.test", TimeoutSeconds = 5 };
        var result = await new SmtpEmailSender(Options.Create(options), factory.CreateLogger<SmtpEmailSender>()).SendAsync(new EmailMessage("s", "b"), CancellationToken.None);
        var text = string.Join("\n", log.Lines);
        foreach (var secret in new[] { Password, Convert.ToBase64String(Encoding.UTF8.GetBytes($"\0user@example.test\0{Password}")), "user@example.test", "owner@example.test" })
        {
            Assert.DoesNotContain(secret, text);
        }

        return (result, text);
    }
}
