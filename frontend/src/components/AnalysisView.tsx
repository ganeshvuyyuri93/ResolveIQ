import { Link } from 'react-router-dom'
import type { Investigation } from '../types/api'
import { Badge, Card, List } from './ui'
import { ConfidenceBadge, MemoryStateBadge } from './StatusBadges'

export function InvestigationMeta({ investigation }: { investigation: Investigation }) {
  const i = investigation
  return (
    <div className="flex flex-wrap items-center gap-1.5 text-xs text-slate-600 dark:text-slate-300">
      <MemoryStateBadge state={i.memoryState} />
      <Badge tone={i.provider === 'offline-heuristic' ? 'warn' : 'neutral'}>
        {i.provider === 'offline-heuristic' ? 'Deterministic heuristics' : `${i.provider} · ${i.modelId}`}
      </Badge>
      {i.degraded && <Badge tone="bad">Degraded</Badge>}
      <span>
        {i.latencyMs} ms total{i.memoryEnabled ? ` · memory ${i.memoryLatencyMs} ms` : ''}
      </span>
      <span>· {new Date(i.createdAtUtc).toLocaleString()}</span>
    </div>
  )
}

export function AnalysisView({ investigation }: { investigation: Investigation }) {
  const { result } = investigation
  return (
    <div className="space-y-4">
      {investigation.degraded && (
        <div role="status" className="rounded-lg border border-amber-300 bg-amber-50 p-3 text-sm text-amber-900 dark:border-amber-700 dark:bg-amber-950 dark:text-amber-100">
          <strong>Degraded mode.</strong> {investigation.degradedReason}
        </div>
      )}
      {investigation.memoryState === 'Unavailable' && (
        <div role="status" className="rounded-lg border border-rose-300 bg-rose-50 p-3 text-sm text-rose-900 dark:border-rose-800 dark:bg-rose-950 dark:text-rose-100">
          <strong>Memory unavailable.</strong> {investigation.memoryError ?? 'Recall failed.'} Analysis below does not use past incidents.
        </div>
      )}

      <Card title="Summary" actions={<InvestigationMeta investigation={investigation} />}>
        <p className="whitespace-pre-line text-sm text-slate-800 dark:text-slate-200">{result.summary}</p>
        {investigation.unsupportedCitationsRemoved > 0 && (
          <p className="mt-2 text-xs text-amber-700 dark:text-amber-300">
            {investigation.unsupportedCitationsRemoved} unsupported incident citation(s) were removed from the model output.
          </p>
        )}
      </Card>

      <Card title="Ranked hypotheses">
        {result.hypotheses.length === 0 ? (
          <p className="text-sm text-slate-500">No hypotheses could be formed from the available data.</p>
        ) : (
          <ol className="space-y-3">
            {result.hypotheses.map((h, idx) => (
              <li key={`${idx}-${h.title}`} className="rounded-lg border border-slate-200 p-3 dark:border-slate-700">
                <div className="flex flex-wrap items-center gap-2">
                  <span className="text-sm font-semibold text-slate-500">#{idx + 1}</span>
                  <h3 className="min-w-0 flex-1 break-words text-sm font-semibold text-slate-900 dark:text-slate-100">{h.title}</h3>
                  <ConfidenceBadge label={h.confidenceLabel} />
                </div>
                <p className="mt-1 text-sm text-slate-700 dark:text-slate-300">{h.rationale}</p>
                {h.supportingEvidence.length > 0 && (
                  <div className="mt-2">
                    <p className="text-xs font-semibold uppercase tracking-wide text-emerald-700 dark:text-emerald-300">Supporting evidence</p>
                    <List items={h.supportingEvidence} />
                  </div>
                )}
                {h.counterEvidence.length > 0 && (
                  <div className="mt-2">
                    <p className="text-xs font-semibold uppercase tracking-wide text-rose-700 dark:text-rose-300">Counter-evidence</p>
                    <List items={h.counterEvidence} />
                  </div>
                )}
              </li>
            ))}
          </ol>
        )}
      </Card>

      <Card title="Safe diagnostic checklist">
        <ol className="space-y-2">
          {result.diagnosticSteps.map((s) => (
            <li key={s.order} className="flex gap-3 rounded-lg border border-slate-200 p-3 dark:border-slate-700">
              <span className="flex h-6 w-6 shrink-0 items-center justify-center rounded-full bg-indigo-100 text-xs font-semibold text-indigo-800 dark:bg-indigo-900 dark:text-indigo-100">
                {s.order}
              </span>
              <div className="min-w-0 space-y-1 text-sm">
                <p className="break-words font-medium text-slate-900 dark:text-slate-100">{s.description}</p>
                {s.expectedObservation && <p className="text-slate-600 dark:text-slate-300">Expect: {s.expectedObservation}</p>}
                {s.safetyNote && <p className="text-xs text-slate-500 dark:text-slate-400">Safety: {s.safetyNote}</p>}
                {s.previouslyFailedIn && (
                  <p className="text-xs font-medium text-rose-700 dark:text-rose-300">⚠ Previously failed in {s.previouslyFailedIn}</p>
                )}
              </div>
            </li>
          ))}
        </ol>
      </Card>

      {result.relatedIncidents.length > 0 && (
        <Card title="Related incidents cited">
          <ul className="space-y-2 text-sm">
            {result.relatedIncidents.map((r) => (
              <li key={r.reference} className="rounded-lg border border-slate-200 p-3 dark:border-slate-700">
                <div className="flex flex-wrap items-center gap-2">
                  {r.incidentId ? (
                    <Link className="font-semibold text-indigo-700 underline dark:text-indigo-300" to={`/incidents/${r.incidentId}`}>
                      {r.reference}
                    </Link>
                  ) : (
                    <span className="font-semibold">{r.reference}</span>
                  )}
                  <Badge tone={r.verified ? 'good' : 'warn'}>{r.verified ? `Verified · ${r.outcome}` : `Unverified · ${r.outcome || 'unknown'}`}</Badge>
                </div>
                <List items={r.matchReasons} />
                {r.differences.length > 0 && <p className="mt-1 text-xs text-amber-700 dark:text-amber-300">Differences: {r.differences.join('; ')}</p>}
              </li>
            ))}
          </ul>
        </Card>
      )}

      <div className="grid gap-4 md:grid-cols-2">
        <Card title="Limitations & unknowns">
          <List items={result.limitations} empty="None reported." />
        </Card>
        <Card title="Information that would help">
          <List items={result.needsMoreInformation} empty="Nothing additional requested." />
        </Card>
      </div>
    </div>
  )
}
