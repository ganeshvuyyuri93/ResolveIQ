import { createContext, useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react'
import { api, ApiError } from '../api/client'
import type { SystemStatus } from '../types/api'

export interface AsyncState<T> {
  data: T | undefined
  error: ApiError | undefined
  loading: boolean
  reload: () => Promise<void>
}

// eslint-disable-next-line react-refresh/only-export-components
export function toApiError(e: unknown): ApiError {
  return e instanceof ApiError ? e : new ApiError(0, e instanceof Error ? e.message : 'Unexpected error')
}

/** Loads data on mount and whenever deps change; ignores stale responses. */
// eslint-disable-next-line react-refresh/only-export-components
export function useAsync<T>(load: () => Promise<T>, deps: unknown[]): AsyncState<T> {
  const [data, setData] = useState<T>()
  const [error, setError] = useState<ApiError>()
  const [loading, setLoading] = useState(true)
  const seq = useRef(0)
  const loadRef = useRef(load)
  loadRef.current = load

  const reload = useCallback(async () => {
    const id = ++seq.current
    setLoading(true)
    setError(undefined)
    try {
      const result = await loadRef.current()
      if (id === seq.current) setData(result)
    } catch (e) {
      if (id === seq.current) setError(toApiError(e))
    } finally {
      if (id === seq.current) setLoading(false)
    }
  }, [])

  // eslint-disable-next-line react-hooks/exhaustive-deps
  useEffect(() => void reload(), deps)
  return { data, error, loading, reload }
}

interface StatusContextValue {
  status: SystemStatus | undefined
  error: ApiError | undefined
  refresh: () => Promise<void>
}

const StatusContext = createContext<StatusContextValue>({ status: undefined, error: undefined, refresh: async () => {} })

export function StatusProvider({ children }: { children: ReactNode }) {
  const { data, error, reload } = useAsync(() => api.status(), [])
  return <StatusContext.Provider value={{ status: data, error, refresh: reload }}>{children}</StatusContext.Provider>
}

// eslint-disable-next-line react-refresh/only-export-components
export const useSystemStatus = () => useContext(StatusContext)
