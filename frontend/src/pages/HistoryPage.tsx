import { useState } from 'react'
import { Link } from 'react-router-dom'
import { api, type ListQuery } from '../api/client'
import { SyncBadge } from '../components/StatusBadges'
import { Badge, Button, Card, EmptyState, ErrorAlert, inputClass, labelClass, Spinner } from '../components/ui'
import { useAsync, useSystemStatus } from '../hooks/useApi'

const statuses = ['', 'New', 'Investigating', 'Resolved', 'Unresolved', 'Reopened']
const outcomes = ['', 'Worked', 'PartiallyWorked', 'Failed', 'Unknown', 'none']

export function HistoryPage() {
  const { status } = useSystemStatus()
  const [filters, setFilters] = useState<ListQuery>({ page: 1, pageSize: 20 })
  const [draft, setDraft] = useState({ search: '', errorType: '', status: '', outcome: '' })
  const { data, error, loading } = useAsync(() => api.list(filters), [JSON.stringify(filters)])

  const apply = (e: React.FormEvent) => {
    e.preventDefault()
    setFilters({ ...draft, page: 1, pageSize: 20 })
  }
  const totalPages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1

  return (
    <div className="space-y-4">
      <Card title="Incident history">
        <form onSubmit={apply} className="grid gap-3 sm:grid-cols-2 lg:grid-cols-5">
          <div className="lg:col-span-2">
            <label htmlFor="h-search" className={labelClass}>
              Search (reference, title, application, signature)
            </label>
            <input id="h-search" className={inputClass} value={draft.search} onChange={(e) => setDraft({ ...draft, search: e.target.value })} />
          </div>
          <div>
            <label htmlFor="h-type" className={labelClass}>
              Error type
            </label>
            <input id="h-type" className={inputClass} placeholder="FileNotFoundException" value={draft.errorType} onChange={(e) => setDraft({ ...draft, errorType: e.target.value })} />
          </div>
          <div>
            <label htmlFor="h-status" className={labelClass}>
              Status
            </label>
            <select id="h-status" className={inputClass} value={draft.status} onChange={(e) => setDraft({ ...draft, status: e.target.value })}>
              {statuses.map((s) => (
                <option key={s} value={s}>
                  {s || 'Any'}
                </option>
              ))}
            </select>
          </div>
          <div>
            <label htmlFor="h-outcome" className={labelClass}>
              Outcome
            </label>
            <select id="h-outcome" className={inputClass} value={draft.outcome} onChange={(e) => setDraft({ ...draft, outcome: e.target.value })}>
              {outcomes.map((s) => (
                <option key={s} value={s}>
                  {s === '' ? 'Any' : s === 'none' ? 'No feedback' : s === 'PartiallyWorked' ? 'Partially worked' : s}
                </option>
              ))}
            </select>
          </div>
          <div className="flex gap-2 sm:col-span-2 lg:col-span-5">
            <Button type="submit">Apply filters</Button>
            <Button
              type="button"
              variant="secondary"
              onClick={() => {
                setDraft({ search: '', errorType: '', status: '', outcome: '' })
                setFilters({ page: 1, pageSize: 20 })
              }}
            >
              Clear
            </Button>
          </div>
        </form>
      </Card>

      <div aria-live="polite">
        {loading && <Spinner />}
        <ErrorAlert error={error} title="Could not load incidents" />
      </div>

      {data && data.items.length === 0 && (
        <EmptyState title="No incidents found">
          <Link to="/" className="underline">
            Investigate an incident
          </Link>{' '}
          or seed synthetic demo data from System status.
        </EmptyState>
      )}

      {data && data.items.length > 0 && (
        <Card>
          <ul className="divide-y divide-slate-200 dark:divide-slate-700">
            {data.items.map((i) => (
              <li key={i.id} className="py-3">
                <div className="flex flex-wrap items-center gap-2">
                  <Link to={`/incidents/${i.id}`} className="font-semibold text-indigo-700 underline dark:text-indigo-300">
                    {i.reference}
                  </Link>
                  <span className="min-w-0 break-words font-medium">{i.title}</span>
                  <Badge tone={i.status === 'Resolved' ? 'good' : i.status === 'Unresolved' || i.status === 'Reopened' ? 'bad' : 'info'}>{i.status}</Badge>
                  {i.latestOutcome && <Badge>{i.latestOutcome}</Badge>}
                  <SyncBadge status={i.memorySyncStatus} memoryMode={status?.memory.mode} />
                  {i.isSynthetic && <Badge tone="accent">Synthetic</Badge>}
                </div>
                <p className="mt-1 break-all font-mono text-xs text-slate-500">
                  {i.errorType}
                  {i.errorCode ? ` · ${i.errorCode}` : ''} · {i.fingerprint}
                </p>
                <p className="text-xs text-slate-500">
                  {[i.application, i.environment, i.component].filter(Boolean).join(' · ')} · {new Date(i.createdAtUtc).toLocaleString()}
                </p>
              </li>
            ))}
          </ul>
          <nav aria-label="Pagination" className="mt-3 flex items-center justify-between text-sm">
            <span>
              {data.total} incident(s) · page {data.page} of {totalPages}
            </span>
            <div className="flex gap-2">
              <Button variant="secondary" disabled={data.page <= 1} onClick={() => setFilters({ ...filters, page: data.page - 1 })}>
                Previous
              </Button>
              <Button variant="secondary" disabled={data.page >= totalPages} onClick={() => setFilters({ ...filters, page: data.page + 1 })}>
                Next
              </Button>
            </div>
          </nav>
        </Card>
      )}
    </div>
  )
}
