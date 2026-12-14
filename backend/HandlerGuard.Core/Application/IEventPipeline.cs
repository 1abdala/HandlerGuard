namespace HandlerGuard.Core.Application;

/// <summary>
/// The simulator's events (MachineFaulted, AlarmRaised, ...) are recorded to the database by a background loop shortly
/// AFTER the engine produced them. A caller that has just seen the machine fault in a snapshot can therefore get ahead of
/// the audit trail and the session record. Anything that writes records which must come after such an event (a diagnostic
/// report, which links to the open fault) waits here first.
/// </summary>
public interface IEventPipeline
{
    /// <summary>
    /// Completes when every engine event raised so far has been handled by all event handlers. Returns false only if that
    /// did not happen within <paramref name="timeout"/> (the loop that records events is not running); the timeout is a
    /// liveness guard, not part of the ordering guarantee.
    /// </summary>
    Task<bool> WaitUntilHandledAsync(TimeSpan timeout, CancellationToken ct = default);
}
