import type {
  AnalyzeIncidentRequest,
  AnalyzeResponse,
  CompareResponse,
  DemoFixture,
  FeedbackRequest,
  IncidentDetail,
  IncidentSummary,
  InsightsResponse,
  PagedResult,
  ProblemDetails,
  SeedResponse,
  SystemStatus,
} from '../types/api'

/** Empty by default so requests go through the Vite dev proxy; set VITE_API_BASE_URL for a separately hosted API. */
export const API_BASE = (import.meta.env.VITE_API_BASE_URL as string | undefined)?.replace(/\/$/, '') ?? ''

export class ApiError extends Error {
  readonly status: number
  readonly correlationId?: string
  readonly details: string[]

  constructor(status: number, message: string, details: string[] = [], correlationId?: string) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.details = details
    this.correlationId = correlationId
  }
}

async function request<T>(path: string, init: RequestInit = {}): Promise<T> {
  let response: Response
  try {
    response = await fetch(`${API_BASE}${path}`, {
      ...init,
      headers: init.body instanceof FormData ? init.headers : { 'Content-Type': 'application/json', ...init.headers },
    })
  } catch {
    throw new ApiError(0, 'Cannot reach the ResolveIQ API. Is the backend running on http://localhost:5080?')
  }

  const text = await response.text()
  if (!response.ok) {
    let problem: ProblemDetails = {}
    try {
      problem = text ? (JSON.parse(text) as ProblemDetails) : {}
    } catch {
      /* non-JSON error body */
    }
    const correlationId = problem.correlationId ?? response.headers.get('X-Correlation-ID') ?? undefined
    const message =
      response.status === 429
        ? 'Too many analysis requests. Wait a minute and try again.'
        : problem.detail || problem.title || `Request failed (HTTP ${response.status}).`
    throw new ApiError(response.status, message, problem.errors ?? [], correlationId)
  }
  return (text ? JSON.parse(text) : undefined) as T
}

const post = <T>(path: string, body?: unknown) =>
  request<T>(path, { method: 'POST', body: body === undefined ? '{}' : JSON.stringify(body) })

export interface ListQuery {
  search?: string
  status?: string
  errorType?: string
  component?: string
  outcome?: string
  page?: number
  pageSize?: number
}

export const api = {
  analyze: (req: AnalyzeIncidentRequest) => post<AnalyzeResponse>('/api/incidents/analyze', req),

  upload: (file: File, fields: Omit<AnalyzeIncidentRequest, 'logText'>) => {
    const form = new FormData()
    form.append('file', file)
    for (const [key, value] of Object.entries(fields)) {
      if (value !== undefined && value !== null && value !== '') form.append(key, String(value))
    }
    return request<AnalyzeResponse>('/api/incidents/upload', { method: 'POST', body: form })
  },

  list: (q: ListQuery = {}) => {
    const params = new URLSearchParams()
    for (const [key, value] of Object.entries(q)) if (value !== undefined && value !== '') params.set(key, String(value))
    const qs = params.toString()
    return request<PagedResult<IncidentSummary>>(`/api/incidents${qs ? `?${qs}` : ''}`)
  },

  get: (id: string) => request<IncidentDetail>(`/api/incidents/${id}`),
  feedback: (id: string, body: FeedbackRequest) => post<IncidentDetail>(`/api/incidents/${id}/feedback`, body),
  syncMemory: (id: string) => post<IncidentDetail>(`/api/incidents/${id}/memory/sync`),
  reanalyze: (id: string, memoryEnabled: boolean) => post<AnalyzeResponse>(`/api/incidents/${id}/reanalyze`, { memoryEnabled }),
  compareExisting: (id: string) => post<CompareResponse>(`/api/incidents/${id}/compare`),
  compareNew: (req: AnalyzeIncidentRequest) => post<CompareResponse>('/api/lab/compare', req),
  insights: (reflect: boolean) => request<InsightsResponse>(`/api/insights/recurring?reflect=${reflect}`),
  status: (probe = false) => request<SystemStatus>(`/api/system/status?probe=${probe}`),
  fixtures: () => request<DemoFixture[]>('/api/demo/fixtures'),
  seed: () => post<SeedResponse>('/api/demo/seed'),
  reset: () => post<{ note: string }>('/api/demo/reset'),
}
