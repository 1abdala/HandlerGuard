using System.Net;
using System.Text.Json;

namespace HandlerGuard.Tests.Integration;

internal static class WorkflowTestKit
{
    public static async Task StartFast(ApiTestClient api, double speed = 8)
    {
        await api.PostAsync("/api/simulation/speed", new { multiplier = speed });
        await api.PostAsync("/api/simulation/start");
        await api.WaitForAsync(s => s.GetProperty("simTime").GetDouble() > 12, TimeSpan.FromSeconds(20), "warm-up");
    }

    public static async Task<JsonElement> FaultMachine(ApiTestClient api, string type, bool recoveryFailsOnce = false)
    {
        await api.PostAsync("/api/faults/inject", new { type, recoveryFailsOnce });
        return await api.WaitForAsync(s => s.GetProperty("state").GetString() == "Faulted", TimeSpan.FromSeconds(40), $"{type} to fault the machine");
    }

    public static async Task<JsonElement> Diagnose(ApiTestClient api, TimeSpan? timeout = null)
    {
        var started = await api.PostAsync("/api/diagnostics/run", new { }, HttpStatusCode.Accepted);
        var id = started.GetProperty("id").GetString()!;
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (DateTime.UtcNow < deadline)
        {
            var run = await api.GetAsync($"/api/diagnostics/investigations/{id}");
            if (run.GetProperty("status").GetString() != "Running")
            {
                return run;
            }

            await Task.Delay(100);
        }

        throw new Xunit.Sdk.XunitException("Diagnostic investigation did not finish in time.");
    }

    public static async Task<JsonElement> WaitForProposal(ApiTestClient api, int id, string status, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        JsonElement p;
        do
        {
            p = await api.GetAsync($"/api/recovery/proposals/{id}");
            if (p.GetProperty("status").GetString() == status)
            {
                return p;
            }

            await Task.Delay(100);
        }
        while (DateTime.UtcNow < deadline);

        throw new Xunit.Sdk.XunitException($"Proposal {id} did not reach {status}; last status {p.GetProperty("status").GetString()}");
    }

    public static int ProposalId(JsonElement investigation) => int.Parse(investigation.GetProperty("proposal").GetProperty("proposalId").GetString()!);
}
