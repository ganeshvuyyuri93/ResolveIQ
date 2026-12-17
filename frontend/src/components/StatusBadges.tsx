import { Badge } from './ui'
import type { ConfidenceLabel, MemoryState, MemorySyncStatus } from '../types/api'
import { useSystemStatus } from '../hooks/useApi'

// eslint-disable-next-line react-refresh/only-export-components
export function isOfflineMemory(mode: string | undefined) {
  return mode !== undefined && mode !== 'live'
}

/** Truthful memory-write state. "Remembered" is only shown when the outbox reports success. */
export function SyncBadge({ status, memoryMode }: { status: MemorySyncStatus; memoryMode?: string }) {
  const offline = isOfflineMemory(memoryMode)
  switch (status) {
    case 'Synced':
      return (
        <Badge tone="good" title={offline ? 'Stored in the offline simulation, not in Hindsight' : 'Retained in Hindsight'}>
          {offline ? 'Remembered (offline simulation)' : 'Remembered'}
        </Badge>
      )
    case 'Pending':
      return <Badge tone="info">Pending sync</Badge>
    case 'Failed':
      return <Badge tone="bad">Sync failed</Badge>
    default:
      return (
        <Badge tone="neutral" title="Only human-verified outcomes are written to memory">
          Not eligible for memory
        </Badge>
      )
  }
}

const memoryStateText: Record<MemoryState, { label: string; tone: 'neutral' | 'good' | 'warn' | 'bad' }> = {
  Disabled: { label: 'Memory OFF', tone: 'neutral' },
  Used: { label: 'Memory used', tone: 'good' },
  NoRelevantMemory: { label: 'No relevant memory', tone: 'warn' },
  Unavailable: { label: 'Memory unavailable', tone: 'bad' },
}

export function MemoryStateBadge({ state }: { state: MemoryState }) {
  const s = memoryStateText[state]
  return <Badge tone={s.tone}>{s.label}</Badge>
}

export function ConfidenceBadge({ label }: { label: ConfidenceLabel }) {
  const tone = label === 'High' ? 'good' : label === 'Medium' ? 'info' : 'neutral'
  return <Badge tone={tone}>{label} confidence</Badge>
}

/** Global mode indicators so offline/demo/degraded modes are never hidden. */
export function ModeBadges() {
  const { status, error } = useSystemStatus()
  if (error) return <Badge tone="bad">API unreachable</Badge>
  if (!status) return null
  return (
    <div className="flex flex-wrap items-center gap-1.5" aria-label="Runtime modes">
      <Badge tone={status.memory.mode === 'live' ? (status.memory.connected ? 'good' : 'bad') : 'warn'} title={status.memory.error ?? undefined}>
        {status.memory.mode === 'live' ? (status.memory.connected ? 'Hindsight live' : 'Hindsight disconnected') : 'Offline memory simulation'}
      </Badge>
      <Badge tone={status.llm.configured ? 'good' : 'warn'}>{status.llm.configured ? `LLM: ${status.llm.model}` : 'Heuristic analysis (no LLM)'}</Badge>
      {!status.memory.enabled && <Badge tone="neutral">Memory disabled</Badge>}
      {status.demoMode && <Badge tone="accent">Demo mode · synthetic data</Badge>}
    </div>
  )
}
