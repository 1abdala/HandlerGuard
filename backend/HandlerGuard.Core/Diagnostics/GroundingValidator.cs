using System.Globalization;
using System.Text.RegularExpressions;

namespace HandlerGuard.Core.Diagnostics;

public sealed record GroundingResult(bool IsGrounded, IReadOnlyList<string> UngroundedNumbers, IReadOnlyList<string> UnknownCodes)
{
    public string Describe() =>
        IsGrounded
            ? "grounded"
            : $"ungrounded numbers [{string.Join(", ", UngroundedNumbers)}], unknown alarm codes [{string.Join(", ", UnknownCodes)}]";
}

/// <summary>
/// Checks that an LLM-written explanation only uses numbers and alarm codes that appear in the evidence the tools
/// returned. Text that fails is discarded in favour of the deterministic explanation.
/// </summary>
public static partial class GroundingValidator
{
    [GeneratedRegex(@"[A-Z]{2,}(?:_[A-Z0-9]+)+")]
    private static partial Regex CodeRegex();

    [GeneratedRegex(@"\bD-\d{4}\b")]
    private static partial Regex DeviceRegex();

    [GeneratedRegex(@"(?<![\w.])-?\d+(?:\.\d+)?")]
    private static partial Regex NumberRegex();

    public static GroundingResult Validate(string text, IEnumerable<double> allowedNumbers, IEnumerable<string> knownCodes)
    {
        var allowed = allowedNumbers.Select(Math.Abs).Distinct().ToList();
        var known = new HashSet<string>(knownCodes, StringComparer.Ordinal);

        var unknownCodes = CodeRegex().Matches(text).Select(m => m.Value).Where(c => !known.Contains(c)).Distinct().ToList();
        var stripped = DeviceRegex().Replace(CodeRegex().Replace(text, " "), " ");

        var ungrounded = new List<string>();
        foreach (Match m in NumberRegex().Matches(stripped))
        {
            var n = Math.Abs(double.Parse(m.Value, CultureInfo.InvariantCulture));
            if (n <= 2 || IsGrounded(n, m.Value, allowed))
            {
                continue;
            }

            ungrounded.Add(m.Value);
        }

        ungrounded = ungrounded.Distinct().ToList();
        return new GroundingResult(ungrounded.Count == 0 && unknownCodes.Count == 0, ungrounded, unknownCodes);
    }

    private static bool IsGrounded(double n, string literal, List<double> allowed)
    {
        var isInteger = !literal.Contains('.', StringComparison.Ordinal);
        foreach (var a in allowed)
        {
            if (Math.Abs(n - a) <= Math.Max(0.051, 0.01 * a))
            {
                return true;
            }

            // "41.6" may legitimately be written as "42" (or "about 40"), but never as an unrelated integer.
            if (isInteger && Math.Abs(n - a) <= 0.5)
            {
                return true;
            }
        }

        return false;
    }
}
