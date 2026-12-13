using Microsoft.AspNetCore.Mvc;

namespace HandlerGuard.Api.Infrastructure;

/// <summary>
/// Browser-facing protections for an API that has no authentication and listens on localhost:
/// <list type="bullet">
/// <item>Cross-site request forgery: a web page in the operator's browser can POST without a body (a "simple request",
/// no CORS preflight) to /api/simulation/reset etc. State-changing requests that carry an <c>Origin</c> header must come
/// from this server's own origin or a configured dev origin; requests without Origin (curl, tests, scripts) are not browsers
/// acting on a page's behalf and are allowed.</item>
/// <item>Hardening headers: clickjacking of the Approve button (frame-ancestors / X-Frame-Options), MIME sniffing, and a
/// restrictive content security policy.</item>
/// </list>
/// DNS rebinding is handled by host filtering (<c>AllowedHosts</c> in appsettings.json).
/// </summary>
public static class WebSecurity
{
    // 'unsafe-inline' for styles only: Recharts and three/drei set inline style attributes. Scripts are same-origin only.
    private const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; " +
        "connect-src 'self'; font-src 'self' data:; worker-src 'self' blob:; object-src 'none'; base-uri 'self'; " +
        "form-action 'self'; frame-ancestors 'none'";

    /// <summary>All request bodies in this API are small JSON documents. Kestrel enforces the same limit for chunked bodies.</summary>
    public const long MaxBodyBytes = 64 * 1024;

    public static IApplicationBuilder UseWebSecurity(this IApplicationBuilder app)
    {
        return app.Use(async (context, next) =>
        {
            var headers = context.Response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Content-Security-Policy"] = ContentSecurityPolicy;
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                headers["Cache-Control"] = "no-store";
            }

            if (context.Request.ContentLength > MaxBodyBytes)
            {
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                await context.Response.WriteAsJsonAsync(new ProblemDetails { Status = StatusCodes.Status413PayloadTooLarge, Title = "Request body too large", Detail = $"The limit is {MaxBodyBytes} bytes." });
                return;
            }

            if (IsStateChanging(context.Request.Method) && context.Request.Headers.TryGetValue("Origin", out var origin) && !IsTrustedOrigin(context, origin.ToString()))
            {
                var problem = new ProblemDetails
                {
                    Status = StatusCodes.Status403Forbidden,
                    Title = "Cross-origin request refused",
                    Detail = $"State-changing requests from origin '{origin}' are not allowed.",
                };
                problem.Extensions["code"] = "origin_not_allowed";
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(problem);
                return;
            }

            await next();
        });
    }

    private static bool IsStateChanging(string method) =>
        !(HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method));

    private static bool IsTrustedOrigin(HttpContext context, string origin)
    {
        var self = $"{context.Request.Scheme}://{context.Request.Host}";
        if (string.Equals(origin, self, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var configured = context.RequestServices.GetRequiredService<IConfiguration>().GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        return configured.Contains(origin, StringComparer.OrdinalIgnoreCase);
    }
}
