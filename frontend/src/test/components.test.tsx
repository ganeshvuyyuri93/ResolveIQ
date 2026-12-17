import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter } from 'react-router-dom'
import { describe, expect, it, vi } from 'vitest'
import { AnalysisView } from '../components/AnalysisView'
import { EvidencePanel } from '../components/EvidencePanel'
import { FeedbackForm, validateFeedback } from '../components/FeedbackForm'
import { checkLogFile, MAX_UPLOAD_BYTES } from '../components/IncidentForm'
import { SyncBadge } from '../components/StatusBadges'
import type { Investigation } from '../types/api'

function investigation(overrides: Partial<Investigation> = {}): Investigation {
  return {
    id: 'inv-1',
    incidentId: 'inc-1',
    provider: 'heuristic',
    modelId: 'heuristic-v1',
    promptVersion: 'v1',
    memoryEnabled: true,
    memoryState: 'NoRelevantMemory',
    memoryMode: 'offline-simulation',
    memoryError: null,
    createdAtUtc: '2025-01-01T00:00:00Z',
    latencyMs: 12,
    memoryLatencyMs: 3,
    degraded: false,
    degradedReason: null,
    unsupportedCitationsRemoved: 0,
    result: {
      summary: 'ADODB provider missing on the app server.',
      hypotheses: [],
      diagnosticSteps: [],
      relatedIncidents: [],
      limitations: [],
      needsMoreInformation: [],
    },
    evidence: [],
    ...overrides,
  }
}

const wrap = (ui: React.ReactElement) => render(<MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>{ui}</MemoryRouter>)

describe('SyncBadge', () => {
  it('labels offline writes honestly', () => {
    render(<SyncBadge status="Synced" memoryMode="offline-simulation" />)
    expect(screen.getByText('Remembered (offline simulation)')).toBeInTheDocument()
  })
  it('shows plain Remembered only for live memory', () => {
    render(<SyncBadge status="Synced" memoryMode="live" />)
    expect(screen.getByText('Remembered')).toBeInTheDocument()
  })
  it('never claims Remembered while pending or failed', () => {
    const { rerender } = render(<SyncBadge status="Pending" memoryMode="live" />)
    expect(screen.getByText('Pending sync')).toBeInTheDocument()
    rerender(<SyncBadge status="Failed" memoryMode="live" />)
    expect(screen.getByText('Sync failed')).toBeInTheDocument()
    expect(screen.queryByText(/Remembered/)).not.toBeInTheDocument()
  })
})

describe('EvidencePanel', () => {
  it('shows the no-relevant-memory empty state', () => {
    wrap(<EvidencePanel investigation={investigation()} />)
    expect(screen.getByText('No relevant memory yet')).toBeInTheDocument()
  })
})

describe('AnalysisView', () => {
  it('warns when a step previously failed', () => {
    const inv = investigation({
      result: {
        ...investigation().result,
        diagnosticSteps: [
          { order: 1, description: 'Restart the service', expectedObservation: 'Service up', safetyNote: '', previouslyFailedIn: 'INC-1042' },
        ],
      },
    })
    wrap(<AnalysisView investigation={inv} />)
    expect(screen.getByText(/Previously failed in INC-1042/)).toBeInTheDocument()
  })
})

describe('validateFeedback', () => {
  it('requires root cause, resolution and verification for Worked', () => {
    const errors = validateFeedback({ outcome: 'Worked', verifiedByHuman: false, attemptedSteps: [] })
    expect(errors).toHaveLength(3)
  })
  it('accepts a failed outcome with an attempted step', () => {
    expect(validateFeedback({ outcome: 'Failed', verifiedByHuman: false, attemptedSteps: [{ description: 'Restarted IIS', outcome: 'Failed' }] })).toEqual([])
  })
})

describe('FeedbackForm', () => {
  it('blocks an unverified Worked submission and submits once valid', async () => {
    const user = userEvent.setup()
    const onSubmit = vi.fn().mockResolvedValue(undefined)
    render(<FeedbackForm onSubmit={onSubmit} />)

    await user.click(screen.getByRole('button', { name: /save feedback/i }))
    expect(onSubmit).not.toHaveBeenCalled()
    expect(screen.getByText(/requires a root cause/)).toBeInTheDocument()

    await user.type(screen.getByLabelText(/Root cause/), 'Provider not registered')
    await user.type(screen.getByLabelText(/Resolution applied/), 'Installed the 32-bit ACE provider')
    await user.click(screen.getByRole('checkbox', { name: /verified/i }))
    await user.click(screen.getByRole('button', { name: /confirm & remember/i }))

    expect(onSubmit).toHaveBeenCalledTimes(1)
    expect(onSubmit.mock.calls[0][0]).toMatchObject({ outcome: 'Worked', verifiedByHuman: true, rootCause: 'Provider not registered' })
  })
})

describe('checkLogFile', () => {
  it('accepts .log and rejects other types, empty and oversize files', () => {
    expect(checkLogFile(new File(['x'], 'app.log'))).toBeNull()
    expect(checkLogFile(new File(['x'], 'app.exe'))).toMatch(/Only .log or .txt/)
    expect(checkLogFile(new File([], 'empty.txt'))).toMatch(/empty/)
    expect(checkLogFile(new File([new Uint8Array(MAX_UPLOAD_BYTES + 1)], 'big.log'))).toMatch(/1 MiB/)
  })
})
