using HandlerGuard.Core.Application;
using Microsoft.AspNetCore.SignalR;

namespace HandlerGuard.Api.Hubs;

/// <summary>
/// Server → client broadcast hub. Commands are intentionally REST-only so every command has an HTTP
/// status code and is testable; the hub only pushes state.
/// </summary>
public class MachineHub : Hub
{
    public const string Path = "/hubs/machine";

    private readonly ILogger<MachineHub> _logger;
    private readonly IMachineController _machine;

    public MachineHub(ILogger<MachineHub> logger, IMachineController machine)
    {
        _logger = logger;
        _machine = machine;
    }

    public override async Task OnConnectedAsync()
    {
        _logger.LogDebug("SignalR client connected: {ConnectionId}", Context.ConnectionId);
        await Clients.Caller.SendAsync(HubEvents.Connected, new { connectionId = Context.ConnectionId, serverTime = DateTimeOffset.UtcNow });

        // A client that connects while paused/stopped would otherwise wait for the next change.
        await Clients.Caller.SendAsync(HubEvents.Snapshot, _machine.GetSnapshot());
        await base.OnConnectedAsync();
    }
}

/// <summary>Names of server → client events. Mirrored in frontend/src/services/hubEvents.ts.</summary>
public static class HubEvents
{
    public const string Connected = "connected";
    public const string Snapshot = "snapshot";
    public const string MachineEvent = "machineEvent";
    public const string AlarmsChanged = "alarmsChanged";
    public const string AgentProgress = "agentProgress";
    public const string ReportReady = "reportReady";
    public const string RecoveryUpdated = "recoveryUpdated";
    public const string FaultChanged = "faultChanged";
    public const string IncidentUpdated = "incidentUpdated";
}
