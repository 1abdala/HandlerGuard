import { useMachineStore } from '../store/machineStore'
import { formatTime } from './AlarmPanel'

export function EventLog() {
  const events = useMachineStore((s) => s.events)
  const recent = events.slice(-60).reverse()
  return (
    <div className="event-log" data-testid="event-log">
      <h3>Machine events</h3>
      {recent.length === 0 ? (
        <p className="empty">No events yet. Start the simulation.</p>
      ) : (
        <ul>
          {recent.map((e) => (
            <li key={`${e.id}-${e.simTime}`} className={`ev ev-${e.type}`}>
              <time
                dateTime={e.timestamp}
                title={`Wall-clock time recorded by the server. Simulated time: ${e.simTime.toFixed(1)} s`}
              >
                {formatTime(e.timestamp)}
              </time>
              <span className="ev-type">{e.type}</span>
              <span className="ev-msg">{e.message}</span>
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}
