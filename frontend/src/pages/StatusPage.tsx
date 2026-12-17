import { useState } from 'react'
import { api, ApiError } from '../api/client'
import { Badge, Button, Card, ErrorAlert, Spinner } from '../components/ui'
import { isOfflineMemory } from '../components/StatusBadges'
import { toApiError, useAsync, useSystemStatus } from '../hooks/useApi'

function Row({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <div className="grid grid-cols-3 gap-2 py-1 text-sm">
      <dt className="text-slate-500 dark:text-slate-400">{label}</dt>
      <dd className="col-span-2 min-w-0 break-words">{children}</dd>
    </div>
  )
}

export function StatusPage() {
  const ctx = useSystemStatus()
  const [probe, setProbe] = useState(false)
  const { data: status, error, loading, reload } = useAsync(() => api.status(probe), [probe])
  const [busy, setBusy] = useState<string>()
  const [message, setMessage] = useState<string>()
  const [actionError, setActionError] = useState<ApiError>()

  async function run(name: string, action: () => Promise<string>) {
    setBusy(name)
    setMessage(undefined)
    setActionError(undefined)
    try {
      setMessage(await action())
      await Promise.all([reload(), ctx.refresh()])
    } catch (e) {
      setActionError(toApiError(e))
    } finally {
      setBusy(undefined)
    }
  }

  const seed = () =>
    run('seed', async () => {
      const r = await api.seed()
      return `Seeded ${r.created.length} incident(s)${r.skipped.length ? `, skipped ${r.skipped.length} already present` : ''}. Memory mode: ${r.memoryMode}.`
    })
  const reset = () => {
    if (!window.confirm('Delete all local incidents and offline memory? A live Hindsight bank is never modified.')) return
    void run('reset', async () => (await api.reset()).note)
  }

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap gap-2">
        <Button variant="secondary" onClick={() => (probe ? void reload() : setProbe(true))} busy={loading}>
          Check connections
        </Button>
      </div>
      <ErrorAlert error={error} title="Could not load status" />
      {!status && loading && <Spinner />}
      {status && (
        <div className="grid gap-6 lg:grid-cols-2">
          <Card title="Memory (Hindsight)">
            <dl>
              <Row label="Mode">
                <Badge tone={isOfflineMemory(status.memory.mode) || !status.memory.enabled ? 'warn' : 'good'}>{status.memory.label}</Badge>
              </Row>
              <Row label="Enabled">{status.memory.enabled ? 'Yes' : 'No'}</Row>
              <Row label="Configured">{status.memory.configured ? 'Yes' : 'No'}</Row>
              <Row label="Connected">{status.memory.connected ? <Badge tone="good">Connected</Badge> : <Badge tone="bad">Not connected</Badge>}</Row>
              {status.memory.endpoint && <Row label="Endpoint">{status.memory.endpoint}</Row>}
              {status.memory.error && <Row label={status.memory.connected ? 'Note' : 'Error'}>{status.memory.error}</Row>}
              <Row label="Tools">{status.memory.availableTools.length ? status.memory.availableTools.join(', ') : '—'}</Row>
            </dl>
            {status.memory.toolMapping.length > 0 && (
              <table className="mt-3 w-full text-left text-xs">
                <caption className="sr-only">Hindsight tool mapping</caption>
                <thead>
                  <tr>
                    <th scope="col" className="py-1">Operation</th>
                    <th scope="col" className="py-1">Tool</th>
                    <th scope="col" className="py-1">Parameters</th>
                  </tr>
                </thead>
                <tbody>
                  {status.memory.toolMapping.map((t) => (
                    <tr key={t.operation} className="border-t border-slate-100 align-top dark:border-slate-800">
                      <td className="py-1">{t.operation}</td>
                      <td className="py-1 font-mono">{t.toolName}</td>
                      <td className="break-words py-1 font-mono">{t.parameters.map((p) => (t.requiredParameters.includes(p) ? `${p}*` : p)).join(', ')}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </Card>
          <Card title="Analysis (LLM)">
            <dl>
              <Row label="Mode">
                <Badge tone={status.llm.configured ? 'good' : 'warn'}>{status.llm.label}</Badge>
              </Row>
              <Row label="Provider">{status.llm.provider}</Row>
              <Row label="Model">{status.llm.model}</Row>
              {status.llm.configuredModel !== status.llm.model && <Row label="Configured model">{status.llm.configuredModel}</Row>}
              {status.llm.probe && (
                <Row label="Probe">{status.llm.probe.ok ? <Badge tone="good">OK</Badge> : <Badge tone="bad">{status.llm.probe.error ?? 'Failed'}</Badge>}</Row>
              )}
            </dl>
          </Card>
          <Card title="Database">
            <dl>
              <Row label="Provider">{status.database.provider}</Row>
              <Row label="Incidents">{status.database.incidents}</Row>
              <Row label="Investigations">{status.database.investigations}</Row>
              <Row label="Feedback">{status.database.feedback}</Row>
            </dl>
          </Card>
          <Card title="Memory outbox">
            <dl>
              {Object.entries(status.outbox).map(([k, v]) => (
                <Row key={k} label={k}>
                  {v}
                </Row>
              ))}
            </dl>
          </Card>
          {status.demoMode && (
            <Card title="Demo data" className="lg:col-span-2">
              <p className="mb-3 text-sm text-slate-600 dark:text-slate-300">
                Seeds synthetic incidents with verified feedback (clearly labeled synthetic). Reset clears local data and offline memory only — it never touches a live
                Hindsight bank.
              </p>
              <div className="flex flex-wrap gap-2">
                <Button onClick={seed} busy={busy === 'seed'} disabled={!!busy}>
                  Seed demo data
                </Button>
                <Button variant="danger" onClick={reset} busy={busy === 'reset'} disabled={!!busy}>
                  Reset demo data
                </Button>
              </div>
              <div aria-live="polite" className="mt-3">
                {message && <p className="text-sm text-emerald-700 dark:text-emerald-300">{message}</p>}
                <ErrorAlert error={actionError} title="Action failed" />
              </div>
            </Card>
          )}
        </div>
      )}
      {status && <p className="text-xs text-slate-500">Server time {new Date(status.serverTimeUtc).toLocaleString()} · secrets are never returned by this endpoint.</p>}
    </div>
  )
}
