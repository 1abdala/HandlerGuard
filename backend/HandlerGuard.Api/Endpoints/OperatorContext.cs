using HandlerGuard.Core.Common;

namespace HandlerGuard.Api.Endpoints;

/// <summary>
/// There is no authentication in this simulation. The operator name is whatever the client reports (default "operator");
/// it is recorded in the audit trail but is not a security boundary.
/// </summary>
public static class OperatorContext
{
    public const string Header = "X-Operator";

    /// <summary>For approvals/rejections: the operator must identify themselves explicitly (body field or X-Operator header).</summary>
    public static string Require(HttpContext http, string? bodyOperator)
    {
        var header = http.Request.Headers[Header].ToString();
        return OperatorName.Normalize(!string.IsNullOrWhiteSpace(bodyOperator) ? bodyOperator : header);
    }

    /// <summary>For commands where a name is optional: falls back to "operator" when none is given, but a given name must be valid.</summary>
    public static string Name(HttpContext http, string? bodyOperator = null)
    {
        var supplied = !string.IsNullOrWhiteSpace(bodyOperator) ? bodyOperator : http.Request.Headers[Header].ToString();
        return string.IsNullOrWhiteSpace(supplied) ? "operator" : OperatorName.Normalize(supplied);
    }
}
