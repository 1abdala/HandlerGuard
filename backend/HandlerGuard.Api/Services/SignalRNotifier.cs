using HandlerGuard.Api.Hubs;
using HandlerGuard.Core.Application;
using Microsoft.AspNetCore.SignalR;

namespace HandlerGuard.Api.Services;

public sealed class SignalRNotifier : IRealtimeNotifier
{
    private readonly IHubContext<MachineHub> _hub;

    public SignalRNotifier(IHubContext<MachineHub> hub)
    {
        _hub = hub;
    }

    public Task SendAsync(string eventName, object payload, CancellationToken ct = default) =>
        _hub.Clients.All.SendAsync(eventName, payload, ct);
}
