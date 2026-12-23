/** Names of server → client SignalR events. Mirrors backend HubEvents. */
export const HubEvents = {
  Connected: 'connected',
  Snapshot: 'snapshot',
  MachineEvent: 'machineEvent',
  AlarmsChanged: 'alarmsChanged',
  AgentProgress: 'agentProgress',
  ReportReady: 'reportReady',
  RecoveryUpdated: 'recoveryUpdated',
  FaultChanged: 'faultChanged',
  IncidentUpdated: 'incidentUpdated',
} as const
