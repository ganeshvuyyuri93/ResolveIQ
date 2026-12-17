import { useId, useState, type FormEvent } from 'react'
import type { AttemptOutcome, AttemptedStep, Feedback, FeedbackOutcome, FeedbackRequest } from '../types/api'
import { Button, inputClass, labelClass } from './ui'

/** Mirrors backend FeedbackRules.Validate so users get immediate, identical feedback. */
// eslint-disable-next-line react-refresh/only-export-components
export function validateFeedback(f: FeedbackRequest): string[] {
  const errors: string[] = []
  const blank = (s?: string) => !s || s.trim() === ''
  if (f.outcome === 'Worked') {
    if (blank(f.rootCause)) errors.push("A 'Worked' outcome requires a root cause.")
    if (blank(f.resolution)) errors.push("A 'Worked' outcome requires the resolution that was applied.")
    if (!f.verifiedByHuman) errors.push("A 'Worked' outcome requires you to confirm you verified it.")
  }
  if (f.outcome === 'PartiallyWorked' && blank(f.resolution)) errors.push("A 'Partially worked' outcome requires a description of what was applied.")
  if (f.outcome === 'Failed' && blank(f.resolution) && f.attemptedSteps.length === 0)
    errors.push("A 'Failed' outcome requires the attempted resolution or at least one attempted step.")
  if (f.attemptedSteps.some((a) => blank(a.description))) errors.push('Attempted steps must have a description.')
  if (f.attemptedSteps.length > 25) errors.push('At most 25 attempted steps are allowed.')
  if ((f.rootCause?.length ?? 0) > 4000 || (f.resolution?.length ?? 0) > 4000) errors.push('Root cause and resolution must be 4000 characters or fewer.')
  return errors
}

const outcomes: { value: FeedbackOutcome; label: string }[] = [
  { value: 'Worked', label: 'Worked' },
  { value: 'PartiallyWorked', label: 'Partially worked' },
  { value: 'Failed', label: 'Failed' },
  { value: 'Unknown', label: 'Unknown / still investigating' },
]

const attemptOutcomes: { value: AttemptOutcome; label: string }[] = [
  { value: 'Failed', label: 'Failed' },
  { value: 'Useful', label: 'Useful (diagnostic)' },
  { value: 'Worked', label: 'Worked (fixed it)' },
  { value: 'NotUseful', label: 'Not useful' },
  { value: 'Unknown', label: 'Unknown' },
]

export interface FeedbackFormProps {
  onSubmit: (request: FeedbackRequest) => Promise<void>
  /** When correcting, the current feedback is pre-filled and the new version supersedes it. */
  correcting?: Feedback
  suggestedSteps?: string[]
  onCancel?: () => void
}

export function FeedbackForm({ onSubmit, correcting, suggestedSteps = [], onCancel }: FeedbackFormProps) {
  const id = useId()
  const [outcome, setOutcome] = useState<FeedbackOutcome>(correcting?.outcome ?? 'Worked')
  const [rootCause, setRootCause] = useState(correcting?.rootCause ?? '')
  const [resolution, setResolution] = useState(correcting?.resolution ?? '')
  const [notes, setNotes] = useState(correcting?.environmentNotes ?? '')
  const [verified, setVerified] = useState(false)
  const [steps, setSteps] = useState<AttemptedStep[]>(correcting?.attemptedSteps ?? [])
  const [errors, setErrors] = useState<string[]>([])
  const [busy, setBusy] = useState(false)

  const request: FeedbackRequest = {
    outcome,
    rootCause,
    resolution,
    verifiedByHuman: verified,
    attemptedSteps: steps,
    environmentNotes: notes,
    correctionOfFeedbackId: correcting?.id ?? null,
  }

  async function submit(e: FormEvent) {
    e.preventDefault()
    const v = validateFeedback(request)
    setErrors(v)
    if (v.length > 0) return
    setBusy(true)
    try {
      await onSubmit({ ...request, attemptedSteps: steps.map((s) => ({ ...s, description: s.description.trim() })) })
    } finally {
      setBusy(false)
    }
  }

  const updateStep = (i: number, patch: Partial<AttemptedStep>) => setSteps((s) => s.map((x, j) => (j === i ? { ...x, ...patch } : x)))
  const unusedSuggestions = suggestedSteps.filter((s) => !steps.some((x) => x.description === s))

  return (
    <form onSubmit={submit} noValidate className="space-y-4" aria-describedby={errors.length ? `${id}-errors` : undefined}>
      {correcting && (
        <p className="rounded-lg bg-amber-50 p-2 text-sm text-amber-900 dark:bg-amber-950 dark:text-amber-100">
          Correcting feedback v{correcting.version}. The new version supersedes it; the old answer is kept for audit but no longer treated as current truth.
        </p>
      )}

      <fieldset>
        <legend className={labelClass}>Outcome</legend>
        <div className="mt-1 flex flex-wrap gap-3">
          {outcomes.map((o) => (
            <label key={o.value} className="flex items-center gap-1.5 text-sm text-slate-800 dark:text-slate-200">
              <input type="radio" name={`${id}-outcome`} value={o.value} checked={outcome === o.value} onChange={() => setOutcome(o.value)} />
              {o.label}
            </label>
          ))}
        </div>
      </fieldset>

      <div>
        <label htmlFor={`${id}-rc`} className={labelClass}>
          Root cause {outcome === 'Worked' && <span className="text-rose-600">*</span>}
        </label>
        <textarea id={`${id}-rc`} rows={2} maxLength={4000} className={inputClass} value={rootCause} onChange={(e) => setRootCause(e.target.value)} />
      </div>
      <div>
        <label htmlFor={`${id}-res`} className={labelClass}>
          Resolution applied {(outcome === 'Worked' || outcome === 'PartiallyWorked') && <span className="text-rose-600">*</span>}
        </label>
        <textarea id={`${id}-res`} rows={2} maxLength={4000} className={inputClass} value={resolution} onChange={(e) => setResolution(e.target.value)} />
      </div>

      <fieldset>
        <legend className={labelClass}>Attempted steps (record failures truthfully)</legend>
        <ul className="mt-1 space-y-2">
          {steps.map((s, i) => (
            <li key={i} className="flex flex-col gap-2 sm:flex-row">
              <label className="sr-only" htmlFor={`${id}-step-${i}`}>
                Step {i + 1} description
              </label>
              <input id={`${id}-step-${i}`} className={`${inputClass} mt-0 sm:flex-1`} value={s.description} onChange={(e) => updateStep(i, { description: e.target.value })} />
              <label className="sr-only" htmlFor={`${id}-step-${i}-o`}>
                Step {i + 1} outcome
              </label>
              <select id={`${id}-step-${i}-o`} className={`${inputClass} mt-0 sm:w-44`} value={s.outcome} onChange={(e) => updateStep(i, { outcome: e.target.value as AttemptOutcome })}>
                {attemptOutcomes.map((o) => (
                  <option key={o.value} value={o.value}>
                    {o.label}
                  </option>
                ))}
              </select>
              <Button type="button" variant="secondary" onClick={() => setSteps((x) => x.filter((_, j) => j !== i))} aria-label={`Remove step ${i + 1}`}>
                Remove
              </Button>
            </li>
          ))}
        </ul>
        <div className="mt-2 flex flex-wrap gap-2">
          <Button type="button" variant="secondary" onClick={() => setSteps((x) => [...x, { description: '', outcome: 'Failed' }])} disabled={steps.length >= 25}>
            + Add step
          </Button>
          {unusedSuggestions.slice(0, 4).map((s) => (
            <Button key={s} type="button" variant="secondary" className="max-w-full truncate" title={s} onClick={() => setSteps((x) => [...x, { description: s, outcome: 'Useful' }])}>
              + {s.length > 40 ? `${s.slice(0, 40)}…` : s}
            </Button>
          ))}
        </div>
      </fieldset>

      <div>
        <label htmlFor={`${id}-notes`} className={labelClass}>
          Environment notes
        </label>
        <input id={`${id}-notes`} className={inputClass} value={notes} onChange={(e) => setNotes(e.target.value)} />
      </div>

      <label className="flex items-start gap-2 text-sm text-slate-800 dark:text-slate-200">
        <input type="checkbox" className="mt-1" checked={verified} onChange={(e) => setVerified(e.target.checked)} />
        <span>
          I verified this outcome myself. Only verified feedback is written to memory, with its true status (failures stay failures).
        </span>
      </label>

      {errors.length > 0 && (
        <div id={`${id}-errors`} role="alert" className="rounded-lg border border-rose-300 bg-rose-50 p-3 text-sm text-rose-900 dark:border-rose-800 dark:bg-rose-950 dark:text-rose-100">
          <ul className="list-disc pl-5">
            {errors.map((e) => (
              <li key={e}>{e}</li>
            ))}
          </ul>
        </div>
      )}

      <div className="flex flex-wrap gap-2">
        <Button type="submit" busy={busy}>
          {verified ? 'Confirm & Remember' : 'Save feedback'}
        </Button>
        {onCancel && (
          <Button type="button" variant="secondary" onClick={onCancel}>
            Cancel
          </Button>
        )}
      </div>
    </form>
  )
}
