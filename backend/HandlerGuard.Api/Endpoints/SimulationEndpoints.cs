using HandlerGuard.Core.Application;
using HandlerGuard.Core.Common;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Simulation;
using Microsoft.Extensions.Options;

namespace HandlerGuard.Api.Endpoints;

public sealed record InjectFaultRequest(string? Type, bool RecoveryFailsOnce = false);

public sealed record SpeedRequest(double Multiplier);

public static class SimulationEndpoints
{
    public static IEndpointRouteBuilder MapSimulationEndpoints(this IEndpointRouteBuilder app)
    {
        var sim = app.MapGroup("/api/simulation");
        sim.MapPost("/start", (IMachineController m) => Do(m, m.Start));
        sim.MapPost("/pause", (IMachineController m) => Do(m, m.Pause));
        sim.MapPost("/resume", (IMachineController m) => Do(m, m.Resume));
        sim.MapPost("/reset", (IMachineController m) => Do(m, m.Reset));
        sim.MapPost("/idle", (IMachineController m) => Do(m, m.RequestIdle));
        sim.MapPost("/speed", (SpeedRequest body, IMachineController m) => Do(m, () => m.SetSpeed(body.Multiplier)));

        var faults = app.MapGroup("/api/faults");
        faults.MapGet("/catalog", () => FaultCatalog.Faults.Select(f => new
        {
            type = f.Type.ToString(),
            name = f.DisplayName,
            description = f.Description,
            component = f.AffectedComponent.ToString(),
            expectedSymptoms = f.ExpectedSymptoms,
            recoveryAction = f.RecoveryAction.ToString(),
        }));
        faults.MapPost("/inject", (InjectFaultRequest body, IMachineController m) =>
        {
            if (!FaultCatalog.TryParseFault(body.Type, out var type))
            {
                throw new ValidationException($"Unknown fault type '{body.Type}'. Allowed: {string.Join(", ", Enum.GetNames<FaultType>())}.", "unknown_fault");
            }

            return Do(m, () => m.InjectFault(type, body.RecoveryFailsOnce));
        });
        faults.MapPost("/clear", (IMachineController m) => Do(m, m.ClearInjectedFault));

        var data = app.MapGroup("/api");
        data.MapGet("/machine/snapshot", (IMachineController m) => m.GetSnapshot());
        data.MapGet("/machine/config", (IOptions<SimulationOptions> options) =>
        {
            var o = options.Value;
            return new
            {
                baselines = new
                {
                    vacuumHoldKpa = o.VacuumHoldKpa,
                    positioningErrorUm = o.PositioningErrorUm,
                    motorTypicalA = o.MotorTypicalA,
                    temperatureC = o.TemperatureBaselineC,
                    visionResponseMs = o.VisionResponseMs,
                    cycleTimeSec = o.CycleTimeBaselineSec,
                },
                thresholds = new
                {
                    vacuumWarnKpa = o.VacuumWarnKpa,
                    vacuumFaultKpa = o.VacuumFaultKpa,
                    positioningWarnUm = o.PositioningWarnUm,
                    positioningFaultUm = o.PositioningFaultUm,
                    motorWarnA = o.MotorWarnA,
                    temperatureWarnC = o.TemperatureWarnC,
                    visionWarnMs = o.VisionWarnMs,
                    visionTimeoutMs = o.VisionTimeoutMs,
                    cycleTimeWarnSec = o.CycleTimeWarnSec,
                },
                layout = new
                {
                    trayX = o.TrayX,
                    stageX = o.StageX,
                    socketX = o.SocketX,
                    gateX = o.GateX,
                    binOffsetY = o.BinOffsetY,
                    pickZ = o.PickZ,
                    placeZ = o.PlaceZ,
                    gripperTopHeight = o.GripperTopHeight,
                    trayCapacity = o.TrayCapacity,
                },
            };
        });
        data.MapGet("/telemetry/recent", (IMachineController m, double? seconds, int? stride) =>
            m.GetRecentTelemetry(Math.Clamp(seconds ?? 120, 1, 600), Math.Clamp(stride ?? 5, 1, 50)));
        data.MapGet("/alarms", (IMachineController m, bool? active) => m.GetAlarms(active ?? false));
        data.MapGet("/events", (IMachineController m, int? limit) => m.GetEvents(limit ?? 100));
        return app;
    }

    private static IResult Do(IMachineController machine, Action command)
    {
        command();
        return Results.Ok(machine.GetSnapshot());
    }
}
