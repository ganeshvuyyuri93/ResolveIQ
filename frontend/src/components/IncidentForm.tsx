import { useId, useRef, useState, type DragEvent, type FormEvent, type ReactNode } from 'react'
import type { AnalyzeIncidentRequest, DemoFixture } from '../types/api'
import { Button, inputClass, labelClass } from './ui'

export const MAX_UPLOAD_BYTES = 1024 * 1024
const allowedExtensions = ['.log', '.txt']

// eslint-disable-next-line react-refresh/only-export-components
export function checkLogFile(file: File): string | null {
  const name = file.name.toLowerCase()
  if (!allowedExtensions.some((e) => name.endsWith(e))) return 'Only .log or .txt files are supported.'
  if (file.size === 0) return 'The file is empty.'
  if (file.size > MAX_UPLOAD_BYTES) return 'The file exceeds the 1 MiB limit.'
  return null
}

export interface IncidentFormValue {
  request: AnalyzeIncidentRequest
  file: File | null
}

interface Props {
  onSubmit: (value: IncidentFormValue) => Promise<void>
  submitLabel: string
  busy?: boolean
  fixtures?: DemoFixture[]
  showMemoryToggle?: boolean
  extraActions?: ReactNode
}

const empty = { title: '', application: '', environment: '', platform: '', component: '', logText: '', reference: '' }

export function IncidentForm({ onSubmit, submitLabel, busy, fixtures = [], showMemoryToggle = true, extraActions }: Props) {
  const id = useId()
  const [fields, setFields] = useState(empty)
  const [memoryEnabled, setMemoryEnabled] = useState(true)
  const [isSynthetic, setIsSynthetic] = useState(false)
  const [file, setFile] = useState<File | null>(null)
  const [fileError, setFileError] = useState<string | null>(null)
  const [formError, setFormError] = useState<string | null>(null)
  const [dragging, setDragging] = useState(false)
  const fileInput = useRef<HTMLInputElement>(null)

  const set = (k: keyof typeof empty) => (e: { target: { value: string } }) => setFields((f) => ({ ...f, [k]: e.target.value }))

  function acceptFile(f: File | undefined) {
    if (!f) return
    const err = checkLogFile(f)
    setFileError(err)
    setFile(err ? null : f)
  }

  function onDrop(e: DragEvent) {
    e.preventDefault()
    setDragging(false)
    acceptFile(e.dataTransfer.files?.[0])
  }

  function loadFixture(reference: string) {
    const fx = fixtures.find((f) => f.reference === reference)
    if (!fx) return
    setFields({
      title: fx.title ?? '',
      application: fx.application ?? '',
      environment: fx.environment ?? '',
      platform: fx.platform ?? '',
      component: fx.component ?? '',
      logText: fx.logText,
      reference: fx.reference,
    })
    setIsSynthetic(true)
    setFile(null)
  }

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (!file && fields.logText.trim() === '') {
      setFormError('Paste a log excerpt or upload a .log/.txt file.')
      return
    }
    setFormError(null)
    const { reference, ...rest } = fields
    await onSubmit({
      request: { ...rest, reference: reference || undefined, memoryEnabled, isSynthetic },
      file,
    })
  }

  return (
    <form onSubmit={submit} noValidate className="space-y-4">
      {fixtures.length > 0 && (
        <div>
          <label htmlFor={`${id}-fx`} className={labelClass}>
            Load a synthetic demo fixture
          </label>
          <select id={`${id}-fx`} className={inputClass} defaultValue="" onChange={(e) => loadFixture(e.target.value)}>
            <option value="" disabled>
              Choose a fixture…
            </option>
            {fixtures.map((f) => (
              <option key={f.reference} value={f.reference}>
                {f.reference} ({f.role}) — {f.description}
              </option>
            ))}
          </select>
        </div>
      )}

      <div className="grid gap-3 sm:grid-cols-2">
        {(
          [
            ['title', 'Title', 'Service fails on startup'],
            ['application', 'Application', 'OrdersAPI'],
            ['environment', 'Environment', 'Test VM, Windows Server'],
            ['platform', 'Platform / runtime', '.NET Framework 4.8'],
            ['component', 'Component', 'Startup'],
            ['reference', 'Reference (optional)', 'INC-1043'],
          ] as const
        ).map(([key, label, placeholder]) => (
          <div key={key}>
            <label htmlFor={`${id}-${key}`} className={labelClass}>
              {label}
            </label>
            <input id={`${id}-${key}`} className={inputClass} placeholder={placeholder} value={fields[key]} onChange={set(key)} maxLength={key === 'title' ? 300 : 200} />
          </div>
        ))}
      </div>

      <div>
        <label htmlFor={`${id}-log`} className={labelClass}>
          Log excerpt
        </label>
        <textarea
          id={`${id}-log`}
          rows={8}
          className={`${inputClass} font-mono text-xs`}
          placeholder="Paste the error and stack trace. Secrets are redacted server-side before storage or analysis."
          value={fields.logText}
          onChange={set('logText')}
          disabled={!!file}
        />
      </div>

      <div
        onDragOver={(e) => {
          e.preventDefault()
          setDragging(true)
        }}
        onDragLeave={() => setDragging(false)}
        onDrop={onDrop}
        className={`rounded-lg border-2 border-dashed p-4 text-center text-sm ${dragging ? 'border-indigo-500 bg-indigo-50 dark:bg-indigo-950' : 'border-slate-300 dark:border-slate-600'}`}
      >
        {file ? (
          <div className="flex flex-wrap items-center justify-center gap-2">
            <span className="break-all">
              {file.name} ({Math.ceil(file.size / 1024)} KiB)
            </span>
            <Button type="button" variant="secondary" onClick={() => setFile(null)}>
              Remove file
            </Button>
          </div>
        ) : (
          <p className="text-slate-600 dark:text-slate-300">
            Drag and drop a .log or .txt file (max 1 MiB), or{' '}
            <button type="button" className="font-medium text-indigo-700 underline dark:text-indigo-300" onClick={() => fileInput.current?.click()}>
              browse
            </button>
          </p>
        )}
        <input ref={fileInput} type="file" accept=".log,.txt,text/plain" className="sr-only" aria-label="Upload log file" onChange={(e) => acceptFile(e.target.files?.[0])} />
        {fileError && (
          <p role="alert" className="mt-2 text-rose-700 dark:text-rose-300">
            {fileError}
          </p>
        )}
      </div>

      <div className="flex flex-wrap items-center gap-4">
        {showMemoryToggle && (
          <label className="flex items-center gap-2 text-sm text-slate-800 dark:text-slate-200">
            <input type="checkbox" checked={memoryEnabled} onChange={(e) => setMemoryEnabled(e.target.checked)} />
            Use memory of past incidents
          </label>
        )}
        <label className="flex items-center gap-2 text-sm text-slate-800 dark:text-slate-200">
          <input type="checkbox" checked={isSynthetic} onChange={(e) => setIsSynthetic(e.target.checked)} />
          Synthetic / test data
        </label>
      </div>

      {formError && (
        <p role="alert" className="text-sm text-rose-700 dark:text-rose-300">
          {formError}
        </p>
      )}

      <div className="flex flex-wrap gap-2">
        <Button type="submit" busy={busy}>
          {submitLabel}
        </Button>
        {extraActions}
      </div>
    </form>
  )
}
