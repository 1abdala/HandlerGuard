using HandlerGuard.Infrastructure.Email;
using Microsoft.Extensions.Options;

namespace HandlerGuard.Api.Infrastructure;

/// <summary>Sends one test email with the app's own mail code and environment settings, without starting the app (see scripts/test-email.ps1).</summary>
internal static class EmailTestCommand
{
    public const string Argument = "--test-email";

    public static async Task<int> RunAsync()
    {
        var options = new EmailOptions();
        try
        {
            EmailOptions.BindFromEnvironment(options);
        }
        catch (InvalidOperationException)
        {
            Console.Error.WriteLine("A HANDLERGUARD_Email__ value is not valid. Check Port and TimeoutSeconds (numbers) and Security (StartTls, Ssl or None).");
            return 1;
        }

        static string Set(string? value) => string.IsNullOrWhiteSpace(value) ? "NOT SET" : "set";
        Console.WriteLine($"Server {options.Host ?? "NOT SET"}:{options.Port}, security {options.Security}");
        Console.WriteLine($"Username {Set(options.Username)}, Password {Set(options.Password)}, From {Set(options.From)}, To {Set(options.To)}");
        if (!options.IsConfigured)
        {
            Console.Error.WriteLine("Host, From and To are needed. Set them in this PowerShell window first (see README, Email).");
            return 1;
        }

        using var logging = LoggerFactory.Create(b => b.AddSimpleConsole(c => c.SingleLine = true));
        var result = await new SmtpEmailSender(Options.Create(options), logging.CreateLogger<SmtpEmailSender>()).SendAsync(
            new EmailMessage("[HandlerGuard] Test email", "This is a test from HandlerGuard. Incident emails will arrive the same way."),
            CancellationToken.None);
        Console.WriteLine(result.Sent ? "SENT: the mail server accepted the test email. Check your inbox and spam folder." : $"NOT SENT: {result.Error}");
        return result.Sent ? 0 : 1;
    }
}
