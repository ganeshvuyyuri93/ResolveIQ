import { useEffect, useRef, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { api, ApiError } from '../api/client'
import { AnalysisView } from '../components/AnalysisView'
import { EvidencePanel } from '../components/EvidencePanel'
import { IncidentForm, type IncidentFormValue } from '../components/IncidentForm'
import { MemoryStateBadge } from '../components/StatusBadges'
import { Badge, Card, ErrorAlert, Spinner } from '../components/ui'
import { toApiError, useAsync, useSystemStatus } from '../hooks/useApi'
import type { CompareResponse, ComparisonMetrics } from '../types/api'

function yesNo(v: boolean, goodWhen: boolean) {
  return <Badge tone={v === goodWhen ? 'good' : 'bad'}>{v ? 'Yes' : 'No'}</Badge>
}

/** Per-row OFF/ON metrics computed by the backend from the two real runs; nothing here is estimated. */
export function MetricsTable({ off, on }: { off: ComparisonMetrics; on: ComparisonMetrics }) {
  const rows: [string, (m: ComparisonMetrics) => React.ReactNode][] = [
    ['Memory state', (m) => <MemoryStateBadge state={m.memoryState} />],
    ['Top hypothesis', (m) => <span className="break-words">{m.topHypothesis ?? '—'}</span>],
    ['Incidents cited', (m) => (m.citedIncidents.length ? m.citedIncidents.join(', ') : 'none')],
    ['Memories recalled / used', (m) => `${m.recalledCount} / ${m.usedEvidenceCount}`],
    ['Known failed fix repeated as step #1', (m) => yesNo(m.failedFixRepeatedAsPrimary, false)],
    ['Unsupported citations removed', (m) => m.unsupportedCitationsRemoved],
    ['Latency', (m) => `${m.latencyMs} ms`],
  ]
  return (
    <div className="overflow-x-auto">
      <table className="w-full min-w-[480px] text-left text-sm">
        <caption className="sr-only">Memory OFF versus ON metrics</caption>
        <thead>
          <tr className="border-b border-slate-200 dark:border-slate-700">
            <th scope="col" className="py-2 pr-3 font-medium">
              Metric
            </th>
            <th scope="col" className="py-2 pr-3 font-medium">
              Memory OFF
            </th>
            <th scope="col" className="py-2 font-medium">
              Memory ON
            </th>
          </tr>
        </thead>
        <tbody>
          {rows.map(([label, render]) => (
            <tr key={label} className="border-b border-slate-100 align-top dark:border-slate-800">
              <th scope="row" className="py-2 pr-3 font-normal text-slate-600 dark:text-slate-300">
                {label}
              </th>
              <td className="py-2 pr-3">{render(off)}</td>
              <td className="py-2">{render(on)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

export function LabPage() {
  const [params] = useSearchParams()
  const incidentId = params.get('incident')
  const { status } = useSystemStatus()
  const fixtures = useAsync(() => (status?.demoMode ? api.fixtures() : Promise.resolve([])), [status?.demoMode])
  const [result, setResult] = useState<CompareResponse>()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<ApiError>()

  async function compare(action: () => Promise<CompareResponse>) {
    setBusy(true)
    setError(undefined)
    try {
      setResult(await action())
    } catch (e) {
      setError(toApiError(e))
    } finally {
      setBusy(false)
    }
  }

  // Guard against StrictMode's double effect run so one visit triggers one comparison.
  const started = useRef<string | null>(null)
  useEffect(() => {
    if (incidentId && started.current !== incidentId) {
      started.current = incidentId
      void compare(() => api.compareExisting(incidentId))
    }
  }, [incidentId])

  async function submit({ request, file }: IncidentFormValue) {
    const logText = file ? await file.text() : request.logText
    await compare(() => api.compareNew({ ...request, logText }))
  }

  return (
    <div className="space-y-6">
      <Card title="Learning Lab — memory OFF vs ON">
        <p className="mb-4 text-sm text-slate-600 dark:text-slate-300">
          Runs the <strong>same incident</strong> twice with the same analyzer and model settings: once without memory and once with recall. Metrics are computed from
          those two real runs.
        </p>
        {!incidentId && <IncidentForm onSubmit={submit} submitLabel="Run comparison" busy={busy} fixtures={fixtures.data ?? []} showMemoryToggle={false} />}
        <div aria-live="polite" className="mt-3">
          {busy && <Spinner label="Running memory OFF and ON…" />}
          <ErrorAlert error={error} title="Comparison failed" />
        </div>
      </Card>

      {result && (
        <>
          <Card
            title={
              <span>
                Results for{' '}
                <Link className="text-indigo-700 underline dark:text-indigo-300" to={`/incidents/${result.incident.id}`}>
                  {result.incident.reference}
                </Link>
              </span>
            }
          >
            <MetricsTable off={result.offMetrics} on={result.onMetrics} />
            {result.knownFailedAttempts.length > 0 && (
              <p className="mt-3 text-sm text-slate-600 dark:text-slate-300">
                Known failed attempts from cited memory: {result.knownFailedAttempts.join('; ')}
              </p>
            )}
          </Card>
          <div className="grid gap-6 xl:grid-cols-2">
            <section aria-labelledby="off-h" className="min-w-0 space-y-4">
              <h2 id="off-h" className="text-lg font-semibold">
                Memory OFF
              </h2>
              <AnalysisView investigation={result.memoryOff} />
            </section>
            <section aria-labelledby="on-h" className="min-w-0 space-y-4">
              <h2 id="on-h" className="text-lg font-semibold">
                Memory ON
              </h2>
              <EvidencePanel investigation={result.memoryOn} />
              <AnalysisView investigation={result.memoryOn} />
            </section>
          </div>
        </>
      )}
    </div>
  )
}
