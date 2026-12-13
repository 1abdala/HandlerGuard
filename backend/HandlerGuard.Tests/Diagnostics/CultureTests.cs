using System.Globalization;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Faults;
using static HandlerGuard.Tests.Diagnostics.DiagnosticTestKit;

namespace HandlerGuard.Tests.Diagnostics;

/// <summary>
/// An operator's Windows may use a decimal comma (de-DE) or non-Latin digits (ar-EG). The backend runs with
/// InvariantGlobalization (Directory.Build.props) so report text and the numeric checks never depend on the OS locale.
/// These tests pin that decision down: if someone removes the setting, number formatting would silently become
/// locale-dependent and the grounding checks could start rejecting the application's own explanations.
/// </summary>
public class CultureTests
{
    [Fact]
    public void The_process_runs_in_invariant_globalization_mode_so_the_os_locale_cannot_change_number_formatting()
    {
        Assert.True(AppContext.TryGetSwitch("System.Globalization.Invariant", out var invariant) && invariant);
        Assert.Throws<CultureNotFoundException>(() => CultureInfo.GetCultureInfo("de-DE"));
        Assert.Equal("38.2", 38.2.ToString("0.0", CultureInfo.CurrentCulture));
    }

    [Fact]
    public void Report_text_uses_a_decimal_point_and_ASCII_digits_and_passes_its_own_validator()
    {
        foreach (var type in Enum.GetValues<FaultType>())
        {
            var tools = Toolbox(new EngineDiagnosticDataSource(new EngineAccessor(Faulted(1, type))));
            var report = tools.GenerateDiagnosticReport();
            var text = string.Join(" ", report.Evidence.Select(e => e.Observation)) + report.Explanation + report.DetectedIssue;

            Assert.DoesNotMatch(@"\d,\d", text);
            Assert.DoesNotMatch(@"[\u0660-\u0669\u06F0-\u06F9]", text);
            Assert.True(NarrativeValidator.Validate(report.Explanation, report, tools.Calls).IsAccepted);
        }
    }
}
