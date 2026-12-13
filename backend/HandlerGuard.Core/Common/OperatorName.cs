namespace HandlerGuard.Core.Common;

/// <summary>
/// Operator names are self-declared labels (there is no authentication) that end up in the audit trail, history views
/// and server logs. They are bounded and free of control characters so they cannot bloat the database or forge log lines.
/// </summary>
public static class OperatorName
{
    public const int MaxLength = 64;

    public static string Normalize(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new ValidationException("An operator name is required.", "operator_required");
        }

        if (trimmed.Length > MaxLength || trimmed.Any(char.IsControl))
        {
            throw new ValidationException($"The operator name must be at most {MaxLength} characters and contain no control characters.", "operator_invalid");
        }

        return trimmed;
    }
}
