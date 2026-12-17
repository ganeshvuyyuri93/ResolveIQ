import { useEffect, useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { api, ApiError } from '../api/client'
import { AnalysisView } from '../components/AnalysisView'
import { EvidencePanel } from '../components/EvidencePanel'
import { FeedbackForm } from '../components/FeedbackForm'
import { SyncBadge } from '../components/StatusBadges'
import { Badge, Button, Card, ErrorAlert, List, Spinner } from '../components/ui'
import { toApiError, useAsync, useSystemStatus } from '../hooks/useApi'
import type { Feedback, FeedbackRequest, IncidentDetail } from '../types/api'

function SignatureCard({ incident }: { incident: IncidentDetail }) {
  const rows: [string, string][] = [
    ['Error type', incident.errorType],
    ['Error code', incident.errorCode],
    ['Stack frame family', incident.stackFrameFamily],
    ['Runtime', incident.runtimeVersion],
    ['Fingerprint', incident.fingerprint],
  ]
  return (
    <Card title="Extracted signature">
      <dl className="grid grid-cols-1 gap-x-4 gap-y-1 text-sm sm:grid-cols-[max-content_1fr]">
        {rows.map(([k, v]) => (
          <div key={k} className="contents">
            <dt className="font-medium text-slate-600 dark:text-slate-400">{k}</dt>
            <dd className="break-all font-mono text-xs leading-5">{v || <span className="text-slate-400">unknown</span>}</dd>
          </div>
        ))}
      </dl>
      {incident.signatures.length > 0 && (
        <ul className="mt-3 space-y-1 text-xs">
          {incident.signatures.map((s, i) => (
            <li key={i} className="break-all rounded bg-slate-100 p-1.5 font-mono dark:bg-slate-800">
              <span className="font-semibold">
                {s.kind} {s.code}
                {s.subject ? ` (${s.subject})` : ''}:
              </span>{' '}
              {s.line}
            </li>
          ))}
        </ul>
      )}
      <div className="mt-3 flex flex-wrap gap-1.5">
        <Badge tone={incident.redactionCount > 0 ? 'info' : 'neutral'}>{incident.redactionCount} secret(s) redacted</Badge>
        {incident.suspiciousInstructionCount > 0 && <Badge tone="warn">{incident.suspiciousInstructionCount} instruction-like line(s) neutralized</Badge>}
        {incident.uncertainFields.map((f) => (
          <Badge key={f} tone="warn">
            Uncertain: {f}
          </Badge>
        ))}
      </div>
      <List items={incident.warnings} />
      <details className="mt-3">
        <summary className="cursor-pointer text-sm text-slate-600 dark:text-slate-300">Sanitized log</summary>
        <pre className="mt-2 max-h-80 overflow-auto whitespace-pre-wrap break-all rounded bg-slate-100 p-2 text-xs dark:bg-slate-800">{incident.sanitizedLog}</pre>
      </details>
    </Card>
  )
}

function FeedbackHistory({ feedback, onCorrect }: { feedback: Feedback[]; onCorrect: (f: Feedback) => void }) {
  if (feedback.length === 0) return <p className="text-sm text-slate-500">No feedback yet.</p>
  return (
    <ol className="space-y-3">
      {feedback.map((f) => (
        <li key={f.id} className={`rounded-lg border p-3 text-sm ${f.isCurrent ? 'border-slate-300 dark:border-slate-600' : 'border-dashed border-slate-300 opacity-75 dark:border-slate-700'}`}>
          <div className="flex flex-wrap items-center gap-1.5">
            <span className="font-semibold">v{f.version}</span>
            <Badge tone={f.outcome === 'Worked' ? 'good' : f.outcome === 'Failed' ? 'bad' : 'warn'}>{f.outcome}</Badge>
            <Badge tone={f.verifiedByHuman ? 'good' : 'neutral'}>{f.verifiedByHuman ? 'Human verified' : 'Not verified'}</Badge>
            {f.isCurrent ? <Badge tone="accent">Current</Badge> : <Badge tone="neutral">Superseded — not current truth</Badge>}
            <span className="text-xs text-slate-500">{new Date(f.submittedAtUtc).toLocaleString()}</span>
          </div>
          {f.rootCause && (
            <p className={`mt-1 ${f.isCurrent ? '' : 'line-through'}`}>
              <span className="font-medium">Root cause:</span> {f.rootCause}
            </p>
          )}
          {f.resolution && (
            <p className={f.isCurrent ? '' : 'line-through'}>
              <span className="font-medium">Resolution:</span> {f.resolution}
            </p>
          )}
          {f.attemptedSteps.length > 0 && (
            <ul className="mt-1 space-y-0.5">
              {f.attemptedSteps.map((s, i) => (
                <li key={i} className="flex flex-wrap items-center gap-1.5">
                  <Badge tone={s.outcome === 'Failed' ? 'bad' : s.outcome === 'Worked' || s.outcome === 'Useful' ? 'good' : 'neutral'}>{s.outcome}</Badge>
                  <span className="break-words">{s.description}</span>
                </li>
              ))}
            </ul>
          )}
          {f.environmentNotes && <p className="mt-1 text-xs text-slate-500">Notes: {f.environmentNotes}</p>}
          {f.isCurrent && (
            <Button variant="secondary" className="mt-2" onClick={() => onCorrect(f)}>
              Correct this feedback
            </Button>
          )}
        </li>
      ))}
    </ol>
  )
}

export function IncidentPage() {
  const { id = '' } = useParams()
  const navigate = useNavigate()
  const { status, refresh: refreshStatus } = useSystemStatus()
  const { data: incident, error, loading, reload } = useAsync(() => api.get(id), [id])
  const [selected, setSelected] = useState(0)
  const [correcting, setCorrecting] = useState<Feedback | undefined>()
  const [showForm, setShowForm] = useState(false)
  const [busy, setBusy] = useState<string>()
  const [actionError, setActionError] = useState<ApiError>()
  const [notice, setNotice] = useState<string>()

  // Poll while a memory write is pending so the badge reflects the outbox truthfully.
  useEffect(() => {
    if (incident?.memorySyncStatus !== 'Pending') return
    const t = setTimeout(() => void reload(), 3000)
    return () => clearTimeout(t)
  }, [incident, reload])

  useEffect(() => setSelected(0), [id])

  async function run(label: string, action: () => Promise<unknown>, success?: string) {
    setBusy(label)
    setActionError(undefined)
    setNotice(undefined)
    try {
      await action()
      if (success) setNotice(success)
      await reload()
      void refreshStatus()
    } catch (e) {
      setActionError(toApiError(e))
    } finally {
      setBusy(undefined)
    }
  }

  async function submitFeedback(req: FeedbackRequest) {
    await run('feedback', async () => {
      await api.feedback(id, req)
      if (req.verifiedByHuman) await api.syncMemory(id)
      setShowForm(false)
      setCorrecting(undefined)
    }, req.verifiedByHuman ? 'Feedback saved and sent to memory.' : 'Feedback saved. Unverified feedback is not written to memory.')
  }

  if (loading && !incident) return <Spinner label="Loading incident…" />
  if (error) return <ErrorAlert error={error} title="Could not load incident" />
  if (!incident) return null

  const investigation = incident.investigations[selected] ?? incident.investigations[0]
  const current = incident.feedback.find((f) => f.isCurrent)
  const memoryMode = status?.memory.mode

  return (
    <div className="space-y-6">
      <div className="flex flex-col gap-3 md:flex-row md:items-start md:justify-between">
        <div className="min-w-0">
          <p className="text-sm text-slate-500">
            <Link to="/incidents" className="underline">
              History
            </Link>{' '}
            / {incident.reference}
          </p>
          <h1 className="break-words text-2xl font-semibold">
            {incident.reference}: {incident.title}
          </h1>
          <div className="mt-1 flex flex-wrap items-center gap-1.5 text-sm text-slate-600 dark:text-slate-300">
            <Badge tone={incident.status === 'Resolved' ? 'good' : incident.status === 'Unresolved' || incident.status === 'Reopened' ? 'bad' : 'info'}>{incident.status}</Badge>
            <SyncBadge status={incident.memorySyncStatus} memoryMode={memoryMode} />
            {incident.isSynthetic && <Badge tone="accent">Synthetic</Badge>}
            <span>
              {[incident.application, incident.environment, incident.platform, incident.component].filter(Boolean).join(' · ')}
            </span>
          </div>
        </div>
        <div className="flex flex-wrap gap-2">
          <Button variant="secondary" busy={busy === 'on'} disabled={!!busy} onClick={() => run('on', () => api.reanalyze(id, true).then(() => setSelected(0)))}>
            Re-analyze (memory ON)
          </Button>
          <Button variant="secondary" busy={busy === 'off'} disabled={!!busy} onClick={() => run('off', () => api.reanalyze(id, false).then(() => setSelected(0)))}>
            Re-analyze (memory OFF)
          </Button>
          <Button variant="secondary" onClick={() => navigate(`/lab?incident=${id}`)}>
            Compare OFF vs ON
          </Button>
        </div>
      </div>

      <div aria-live="polite">
        {notice && <p className="rounded-lg bg-emerald-50 p-2 text-sm text-emerald-900 dark:bg-emerald-950 dark:text-emerald-100">{notice}</p>}
        <ErrorAlert error={actionError} title="Action failed" />
      </div>

      <div className="grid gap-6 xl:grid-cols-[minmax(0,3fr)_minmax(0,2fr)]">
        <div className="min-w-0 space-y-4">
          {incident.investigations.length > 1 && (
            <div>
              <label htmlFor="inv-select" className="text-sm font-medium text-slate-700 dark:text-slate-200">
                Analysis run
              </label>
              <select id="inv-select" className="ml-2 rounded border border-slate-300 bg-white px-2 py-1 text-sm dark:border-slate-600 dark:bg-slate-800" value={selected} onChange={(e) => setSelected(Number(e.target.value))}>
                {incident.investigations.map((inv, i) => (
                  <option key={inv.id} value={i}>
                    {i === 0 ? 'Latest' : `#${incident.investigations.length - i}`} · memory {inv.memoryEnabled ? 'ON' : 'OFF'} · {new Date(inv.createdAtUtc).toLocaleTimeString()}
                  </option>
                ))}
              </select>
            </div>
          )}
          {investigation ? <AnalysisView investigation={investigation} /> : <p className="text-sm">No analysis has been run.</p>}
        </div>

        <div className="min-w-0 space-y-4">
          {investigation && <EvidencePanel investigation={investigation} />}

          <Card
            title="Resolution feedback"
            actions={
              !showForm && (
                <Button
                  onClick={() => {
                    setCorrecting(undefined)
                    setShowForm(true)
                  }}
                >
                  {current ? 'Add feedback' : 'Record outcome'}
                </Button>
              )
            }
          >
            {showForm ? (
              <FeedbackForm
                key={correcting?.id ?? 'new'}
                correcting={correcting}
                suggestedSteps={investigation?.result.diagnosticSteps.map((s) => s.description) ?? []}
                onSubmit={submitFeedback}
                onCancel={() => {
                  setShowForm(false)
                  setCorrecting(undefined)
                }}
              />
            ) : (
              <FeedbackHistory
                feedback={incident.feedback}
                onCorrect={(f) => {
                  setCorrecting(f)
                  setShowForm(true)
                }}
              />
            )}
          </Card>

          <Card
            title="Memory writes"
            actions={
              incident.memoryWrites.length > 0 && (
                <Button variant="secondary" busy={busy === 'sync'} disabled={!!busy} onClick={() => run('sync', () => api.syncMemory(id))}>
                  {incident.memorySyncStatus === 'Failed' ? 'Retry sync' : 'Sync now'}
                </Button>
              )
            }
          >
            {incident.memoryWrites.length === 0 ? (
              <p className="text-sm text-slate-500">Nothing queued. Only human-verified feedback is written to memory.</p>
            ) : (
              <ul className="space-y-2 text-sm">
                {incident.memoryWrites.map((w) => (
                  <li key={w.id} className="flex flex-wrap items-center gap-1.5">
                    <span className="font-medium">Feedback v{w.feedbackVersion}</span>
                    <Badge tone={w.status === 'Succeeded' ? 'good' : w.status === 'Failed' ? 'bad' : w.status === 'Skipped' ? 'neutral' : 'info'}>{w.status}</Badge>
                    <span className="text-xs text-slate-500">{w.attempts} attempt(s)</span>
                    {w.lastError && <span className="w-full break-words text-xs text-rose-700 dark:text-rose-300">{w.lastError}</span>}
                  </li>
                ))}
              </ul>
            )}
          </Card>

          <SignatureCard incident={incident} />
        </div>
      </div>
    </div>
  )
}
