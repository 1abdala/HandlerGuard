/** Mirrors backend GET /api/health. */
export interface HealthResponse {
  status: 'ok' | 'degraded'
  version: string
  serverTime: string
  database: boolean
  llmConfigured: boolean
}

export type ConnectionState = 'connecting' | 'connected' | 'reconnecting' | 'disconnected'

/** RFC 7807 problem details returned by the API on errors. */
export interface ApiProblem {
  status: number
  title: string
  detail?: string
  code?: string
}
