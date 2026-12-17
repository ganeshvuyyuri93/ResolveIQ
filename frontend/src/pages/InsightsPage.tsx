import { useState } from 'react'
import { Link } from 'react-router-dom'
import { api, ApiError } from '../api/client'
import { Badge, Button, Card, EmptyState, ErrorAlert, List, Spinner } from '../components/ui'
import { toApiError, useAsync } from '../hooks/useApi'
import type { Reflection } from '../types/api'

function ReflectionCard({ reflection }: { reflection: Reflection }) {
  return (
    <div className="space-y-2">
      <div className="flex flex-wrap gap-2">
        <Badge tone="warn">{reflection.label}</Badge>
        <Badge tone="info">Memory: {reflection.memoryMode}</Badge>
        {reflection.latencyMs > 0 && <Badge>{reflection.latencyMs} ms</Badge>}
      </div>
      {reflection.error && <ErrorAlert error={reflection.error} title="Reflection unavailable" />}
      {reflection.text && <p className="whitespace-pre-wrap break-words text-sm">{reflection.text}</p>}
      {reflection.citedIncidents.length > 0 && <p className="text-sm">Cites known incidents: {reflection.citedIncidents.join(', ')}</p>}
      {reflection.unsupportedCitations.length > 0 && (
        <p className="text-sm text-rose-700 dark:text-rose-300">
          Removed references not found in local history: {reflection.unsupportedCitations.join(', ')}
        </p>
      )}
      <p className="text-xs text-slate-500">This is an inference over memory, not verified fact. Confirm against the linked incidents.</p>
    </div>
  )
}

export function InsightsPage() {
  const { data, error, loading } = useAsync(() => api.insights(false), [])
  const [reflection, setReflection] = useState<Reflection>()
  const [busy, setBusy] = useState(false)
  const [reflectError, setReflectError] = useState<ApiError>()

  async function reflect() {
    setBusy(true)
    setReflectError(undefined)
    try {
      setReflection((await api.insights(true)).reflection)
    } catch (e) {
      setReflectError(toApiError(e))
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="space-y-6">
      <Card
        title="Recurring patterns"
        actions={
          <Button onClick={reflect} busy={busy}>
            Reflect with memory
          </Button>
        }
      >
        <p className="text-sm text-slate-600 dark:text-slate-300">
          Groups are computed deterministically from stored incidents that share a normalized error signature. Reflection asks the memory provider to summarize
          patterns and is labeled as AI-generated.
        </p>
        <div aria-live="polite" className="mt-3 space-y-3">
          {busy && <Spinner label="Reflecting…" />}
          <ErrorAlert error={reflectError} title="Reflection failed" />
          {reflection && <ReflectionCard reflection={reflection} />}
        </div>
      </Card>

      {loading && <Spinner />}
      <ErrorAlert error={error} title="Could not load insights" />
      {data && data.patterns.length === 0 && (
        <EmptyState title="No recurring patterns yet">Patterns appear when two or more incidents share an error signature and have feedback.</EmptyState>
      )}
      {data?.patterns.map((p) => (
        <Card
          key={p.signature}
          title={
            <span className="break-words">
              {p.errorType}
              {p.errorCode ? ` · ${p.errorCode}` : ''}
            </span>
          }
          actions={<Badge tone="accent">{p.count} incidents</Badge>}
        >
          <p className="mb-3 break-all font-mono text-xs text-slate-500">{p.signature}</p>
          <ul className="space-y-3">
            {p.incidents.map((i) => (
              <li key={i.incidentId} className="rounded-lg border border-slate-200 p-3 dark:border-slate-700">
                <div className="flex flex-wrap items-center gap-2">
                  <Link to={`/incidents/${i.incidentId}`} className="font-semibold text-indigo-700 underline dark:text-indigo-300">
                    {i.reference}
                  </Link>
                  <Badge tone={i.outcome === 'Worked' ? 'good' : i.outcome === 'Failed' ? 'bad' : 'neutral'}>{i.outcome}</Badge>
                  {i.feedbackVersion > 0 && (i.verified ? <Badge tone="good">Verified</Badge> : <Badge tone="warn">Unverified</Badge>)}
                  {i.feedbackVersion > 0 && <Badge>v{i.feedbackVersion}</Badge>}
                </div>
                {i.rootCause && (
                  <p className="mt-1 break-words text-sm">
                    <span className="font-medium">Root cause:</span> {i.rootCause}
                  </p>
                )}
                {i.resolution && (
                  <p className="break-words text-sm">
                    <span className="font-medium">Resolution:</span> {i.resolution}
                  </p>
                )}
                {i.failedAttempts.length > 0 && (
                  <div className="mt-1">
                    <p className="text-sm font-medium">Failed attempts</p>
                    <List items={i.failedAttempts} />
                  </div>
                )}
              </li>
            ))}
          </ul>
        </Card>
      ))}
    </div>
  )
}
