import { useEffect } from 'react'
import { api } from '../services/api'
import { MachineHubClient, type HubFactory } from '../services/hubClient'
import { useAppStore } from '../store/appStore'

/**
 * Opens the SignalR connection and loads backend health. Mounted once at the app root.
 * `factory` exists so tests can supply a fake hub.
 */
export function useBackendLink(factory?: HubFactory): void {
  const { setConnection, setHealth, setHealthError } = useAppStore.getState()

  useEffect(() => {
    const client = new MachineHubClient('/hubs/machine', setConnection, factory)
    void client.start()

    let cancelled = false
    const loadHealth = () =>
      api
        .health()
        .then((h) => !cancelled && setHealth(h))
        .catch((e: Error) => !cancelled && setHealthError(e.message))
    void loadHealth()
    const poll = setInterval(() => void loadHealth(), 10000)

    return () => {
      cancelled = true
      clearInterval(poll)
      void client.stop()
    }
  }, [factory, setConnection, setHealth, setHealthError])
}
