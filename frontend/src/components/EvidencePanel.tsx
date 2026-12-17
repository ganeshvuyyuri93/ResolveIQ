import { Link } from 'react-router-dom'
import type { Investigation, MemoryEvidence } from '../types/api'
import { Badge, Card, EmptyState, List } from './ui'
import { isOfflineMemory } from './StatusBadges'

const provenanceText: Record<MemoryEvidence['provenance'], string> = {
  LocalVerified: 'Matches local verified record',
  LocalUnverified: 'Local record not verified',
  Superseded: 'Superseded by a correction',
  NotFoundLocally: 'No matching local record',
}

function EvidenceCard({ e }: { e: MemoryEvidence }) {
  return (
    <article className="rounded-lg border border-slate-200 p-3 text-sm dark:border-slate-700" aria-label={`Memory evidence ${e.reference || 'unattributed'}`}>
      <div className="flex flex-wrap items-center gap-2">
        {e.incidentId ? (
          <Link to={`/incidents/${e.incidentId}`} className="font-semibold text-indigo-700 underline dark:text-indigo-300">
            {e.reference}
          </Link>
        ) : (
          <span className="font-semibold">{e.reference || 'Unattributed memory'}</span>
        )}
        <Badge tone={e.verified ? 'good' : 'warn'}>{e.verified ? `Verified · ${e.outcome ?? ''}` : `Unverified${e.outcome ? ` · ${e.outcome}` : ''}`}</Badge>
        <Badge tone={e.strength === 'Strong' ? 'good' : e.strength === 'Moderate' ? 'info' : 'neutral'}>{e.strength} match</Badge>
        {e.currentFeedbackVersion != null && <Badge>feedback v{e.currentFeedbackVersion}</Badge>}
        {e.providerScore != null && <span className="text-xs text-slate-500">score {e.providerScore.toFixed(2)}</span>}
      </div>
      <p className="mt-1 text-xs text-slate-500 dark:text-slate-400">
        {provenanceText[e.provenance]}
        {e.provenanceNote ? ` — ${e.provenanceNote}` : ''}
      </p>
      {e.rootCause && (
        <p className="mt-2">
          <span className="font-medium">Root cause:</span> {e.rootCause}
        </p>
      )}
      {e.resolution && (
        <p>
          <span className="font-medium">Resolution:</span> {e.resolution}
        </p>
      )}
      {e.matchReasons.length > 0 && (
        <div className="mt-2">
          <p className="text-xs font-semibold uppercase tracking-wide text-slate-500">Why it matched</p>
          <List items={e.matchReasons} />
        </div>
      )}
      {e.differences.length > 0 && (
        <div className="mt-2">
          <p className="text-xs font-semibold uppercase tracking-wide text-amber-700 dark:text-amber-300">Differences</p>
          <List items={e.differences} />
        </div>
      )}
      {e.failedAttempts.length > 0 && (
        <div className="mt-2">
          <p className="text-xs font-semibold uppercase tracking-wide text-rose-700 dark:text-rose-300">Previously failed</p>
          <List items={e.failedAttempts} />
        </div>
      )}
      {e.usefulAttempts.length > 0 && (
        <div className="mt-2">
          <p className="text-xs font-semibold uppercase tracking-wide text-emerald-700 dark:text-emerald-300">Previously useful</p>
          <List items={e.usefulAttempts} />
        </div>
      )}
      {e.usedForGuidance && e.influence && <p className="mt-2 rounded bg-indigo-50 p-2 text-indigo-900 dark:bg-indigo-950 dark:text-indigo-100">Influence: {e.influence}</p>}
      {!e.usedForGuidance && e.exclusionReason && <p className="mt-2 text-xs text-slate-500">Not used: {e.exclusionReason}</p>}
    </article>
  )
}

/** Shows recalled memory: evidence that shaped guidance, plus recalled items that were rejected and why. */
export function EvidencePanel({ investigation }: { investigation: Investigation }) {
  const used = investigation.evidence.filter((e) => e.usedForGuidance)
  const unused = investigation.evidence.filter((e) => !e.usedForGuidance)
  const offline = isOfflineMemory(investigation.memoryMode)

  let body
  if (investigation.memoryState === 'Disabled') {
    body = <EmptyState title="Memory was OFF for this analysis">No past incidents were recalled.</EmptyState>
  } else if (investigation.memoryState === 'Unavailable') {
    body = <EmptyState title="Memory unavailable">{investigation.memoryError ?? 'Recall failed.'}</EmptyState>
  } else if (used.length === 0) {
    body = (
      <EmptyState title="No relevant memory yet">
        Nothing recalled was verified and similar enough to influence guidance. Confirm a resolution to teach ResolveIQ.
      </EmptyState>
    )
  } else {
    body = (
      <div className="space-y-3">
        {used.map((e, i) => (
          <EvidenceCard key={`${e.reference}-${i}`} e={e} />
        ))}
      </div>
    )
  }

  return (
    <Card
      title="Memory evidence"
      actions={offline && investigation.memoryState !== 'Disabled' ? <Badge tone="warn">Offline simulation — not Hindsight</Badge> : undefined}
    >
      {body}
      {unused.length > 0 && (
        <details className="mt-3">
          <summary className="cursor-pointer text-sm text-slate-600 dark:text-slate-300">
            {unused.length} recalled item(s) not used for guidance
          </summary>
          <div className="mt-2 space-y-3">
            {unused.map((e, i) => (
              <EvidenceCard key={`${e.reference}-u${i}`} e={e} />
            ))}
          </div>
        </details>
      )}
    </Card>
  )
}
