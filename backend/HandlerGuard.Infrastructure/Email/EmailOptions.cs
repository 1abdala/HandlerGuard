using System.Net;
using Microsoft.Extensions.Configuration;

namespace HandlerGuard.Infrastructure.Email;

public enum EmailSecurity
{
    /// <summary>Upgrade to TLS and fail if the server cannot (usual for port 587).</summary>
    StartTls,

    /// <summary>TLS from the start (usual for port 465).</summary>
    Ssl,

    /// <summary>No encryption. Only for a test server on this computer when a password is set.</summary>
    None,
}

/// <summary>
/// SMTP settings. They are read from <c>HANDLERGUARD_Email__*</c> environment variables only, so a password placed in
/// appsettings.json (which is in the repository) has no effect.
/// </summary>
public sealed class EmailOptions
{
    public string? Host { get; set; }

    public int Port { get; set; } = 587;

    public EmailSecurity Security { get; set; } = EmailSecurity.StartTls;

    public string? Username { get; set; }

    public string? Password { get; set; }

    public string? From { get; set; }

    /// <summary>One address, or several separated by commas.</summary>
    public string? To { get; set; }

    public int TimeoutSeconds { get; set; } = 20;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From) && !string.IsNullOrWhiteSpace(To);

    public bool WouldSendPasswordInClear =>
        Security == EmailSecurity.None && !string.IsNullOrEmpty(Password) && Host != "localhost" && !(IPAddress.TryParse(Host, out var ip) && IPAddress.IsLoopback(ip));

    public static void BindFromEnvironment(EmailOptions options) =>
        new ConfigurationBuilder().AddEnvironmentVariables("HANDLERGUARD_").Build().GetSection("Email").Bind(options);
}
