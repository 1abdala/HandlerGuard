namespace HandlerGuard.Core.Simulation;

/// <summary>Tracks active alarms and the full alarm history of a session. Alarms are de-duplicated by code.</summary>
public sealed class AlarmManager
{
    private readonly List<AlarmInfo> _all = [];
    private int _nextId = 1;

    public IReadOnlyList<AlarmInfo> All => _all;

    public IReadOnlyList<AlarmInfo> Active => _all.Where(a => a.Active).ToList();

    public bool IsActive(string code) => _all.Any(a => a.Active && a.Code == code);

    /// <summary>Raises an alarm unless one with the same code is already active. Returns the new alarm or null.</summary>
    public AlarmInfo? Raise(string code, AlarmSeverity severity, ComponentId component, string message, double simTime, DateTimeOffset timestamp)
    {
        if (IsActive(code))
        {
            return null;
        }

        var alarm = new AlarmInfo(_nextId++, code, severity, component, message, simTime, timestamp, true, null, null, null);
        _all.Add(alarm);
        return alarm;
    }

    public AlarmInfo? Clear(string code, string reason, double simTime, DateTimeOffset timestamp)
    {
        var index = _all.FindIndex(a => a.Active && a.Code == code);
        if (index < 0)
        {
            return null;
        }

        var cleared = _all[index] with { Active = false, ClearedAtSimTime = simTime, ClearedAt = timestamp, ClearReason = reason };
        _all[index] = cleared;
        return cleared;
    }

    public IReadOnlyList<AlarmInfo> ClearAll(string reason, double simTime, DateTimeOffset timestamp)
    {
        var cleared = new List<AlarmInfo>();
        foreach (var code in Active.Select(a => a.Code).ToList())
        {
            var c = Clear(code, reason, simTime, timestamp);
            if (c is not null)
            {
                cleared.Add(c);
            }
        }

        return cleared;
    }
}
