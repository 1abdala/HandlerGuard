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

    public MachineHub(ILogger<MachineHub> logger)
    {
        _logger = logger;
    }

    public override async Task OnConnectedAsync()
    {
        _logger.LogDebug("SignalR client connected: {ConnectionId}", Context.ConnectionId);
        await Clients.Caller.SendAsync(HubEvents.Connected, new { connectionId = Context.ConnectionId, serverTime = DateTimeOffset.UtcNow });
        await base.OnConnectedAsync();
    }
}

/// <summary>Names of server → client events. Mirrored in frontend/src/services/hubEvents.ts.</summary>
public static class HubEvents
{
    public const string Connected = "connected";
    public const string Snapshot = "snapshot";
    public const string AlarmsChanged = "alarmsChanged";
    public const string AgentProgress = "agentProgress";
    public const string ReportReady = "reportReady";
    public const string RecoveryUpdated = "recoveryUpdated";
    public const string FaultChanged = "faultChanged";
}
