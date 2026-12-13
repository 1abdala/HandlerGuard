import type { ApiProblem, HealthResponse } from '../types/api'

/** Error thrown for any non-2xx API response, carrying the server's problem details. */
export class ApiError extends Error {
  readonly status: number
  readonly code?: string

  constructor(problem: ApiProblem, cause?: unknown) {
    super(problem.detail ?? problem.title, { cause })
    this.name = 'ApiError'
    this.status = problem.status
    this.code = problem.code
  }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  let response: Response
  try {
    response = await fetch(path, {
      ...init,
      headers: { 'Content-Type': 'application/json', ...init?.headers },
    })
  } catch (cause) {
    throw new ApiError(
      {
        status: 0,
        title: 'Backend unreachable',
        detail: 'Cannot reach the HandlerGuard backend.',
        code: 'network',
      },
      cause,
    )
  }

  if (!response.ok) {
    let problem: ApiProblem = { status: response.status, title: response.statusText }
    try {
      problem = { ...problem, ...(await response.json()) }
    } catch {
      // Non-JSON error body: keep the status line.
    }
    throw new ApiError(problem)
  }
  return response.status === 204 ? (undefined as T) : ((await response.json()) as T)
}

export const api = {
  get: <T>(path: string) => request<T>(path),
  post: <T>(path: string, body?: unknown) =>
    request<T>(path, { method: 'POST', body: body === undefined ? undefined : JSON.stringify(body) }),
  health: () => request<HealthResponse>('/api/health'),
}
