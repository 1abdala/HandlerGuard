/** Names of server → client SignalR events. Mirrors backend HubEvents. */
export const HubEvents = {
  Connected: 'connected',
  Snapshot: 'snapshot',
  AlarmsChanged: 'alarmsChanged',
  AgentProgress: 'agentProgress',
  ReportReady: 'reportReady',
  RecoveryUpdated: 'recoveryUpdated',
  FaultChanged: 'faultChanged',
} as const
