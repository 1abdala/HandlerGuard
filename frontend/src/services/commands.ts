import { setLatestSnapshot } from '../store/liveState'
import { useMachineStore } from '../store/machineStore'
import type { MachineSnapshot } from '../types/machine'

/**
 * Runs an operator command. On success the returned snapshot is applied immediately (SignalR will confirm it);
 * on failure the server's problem detail is shown to the operator instead of failing silently.
 */
export async function runCommand(command: () => Promise<MachineSnapshot | void>): Promise<boolean> {
  const store = useMachineStore.getState()
  store.setCommandError(null)
  try {
    const snapshot = await command()
    if (snapshot) {
      setLatestSnapshot(snapshot)
      store.setView(snapshot)
    }
    return true
  } catch (e) {
    store.setCommandError(e instanceof Error ? e.message : 'Command failed')
    return false
  }
}
