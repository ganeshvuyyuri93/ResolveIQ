import { useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, ApiError } from '../api/client'
import { IncidentForm, type IncidentFormValue } from '../components/IncidentForm'
import { Card, ErrorAlert } from '../components/ui'
import { toApiError, useAsync, useSystemStatus } from '../hooks/useApi'

export function InvestigatePage() {
  const navigate = useNavigate()
  const { status, refresh } = useSystemStatus()
  const fixtures = useAsync(() => (status?.demoMode ? api.fixtures() : Promise.resolve([])), [status?.demoMode])
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<ApiError>()

  async function submit({ request, file }: IncidentFormValue) {
    setBusy(true)
    setError(undefined)
    try {
      const { logText, ...meta } = request
      const res = file ? await api.upload(file, meta) : await api.analyze({ ...request, logText })
      void refresh()
      navigate(`/incidents/${res.incident.id}`)
    } catch (e) {
      setError(toApiError(e))
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="grid gap-6 lg:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]">
      <Card title="Investigate an incident">
        <IncidentForm onSubmit={submit} submitLabel="Analyze incident" busy={busy} fixtures={fixtures.data ?? []} />
        <div aria-live="polite" className="mt-4">
          {busy && <p className="text-sm text-slate-600 dark:text-slate-300">Sanitizing log, recalling memory and analyzing…</p>}
          <ErrorAlert error={error} title="Analysis failed" />
        </div>
      </Card>
      <Card title="How it works">
        <ol className="list-decimal space-y-2 pl-5 text-sm text-slate-700 dark:text-slate-300">
          <li>The log is validated, secrets are redacted, and a deterministic error signature is extracted.</li>
          <li>With memory on, similar past incidents are recalled from Hindsight and checked against local verified records.</li>
          <li>The analyzer ranks hypotheses and a safe diagnostic checklist, citing only real recalled incidents.</li>
          <li>Record what you tried and what worked. Verified outcomes are remembered for the next incident — including failed fixes.</li>
        </ol>
      </Card>
    </div>
  )
}
