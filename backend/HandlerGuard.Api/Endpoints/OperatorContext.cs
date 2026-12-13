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
        var name = !string.IsNullOrWhiteSpace(bodyOperator) ? bodyOperator : header;
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new HandlerGuard.Core.Common.ValidationException("Approving or rejecting a recovery requires an operator name.", "operator_required");
        }

        return name.Trim();
    }

    public static string Name(HttpContext http, string? bodyOperator = null)
    {
        if (!string.IsNullOrWhiteSpace(bodyOperator))
        {
            return bodyOperator.Trim();
        }

        var header = http.Request.Headers[Header].ToString();
        return string.IsNullOrWhiteSpace(header) ? "operator" : header.Trim();
    }
}
