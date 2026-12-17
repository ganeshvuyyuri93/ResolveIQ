// Mirrors backend DTOs in ResolveIQ.Application/Dtos and ResolveIQ.Domain. Enums serialize as strings.

export type IncidentStatus = 'New' | 'Investigating' | 'Resolved' | 'Unresolved' | 'Reopened'
export type MemorySyncStatus = 'NotEligible' | 'Pending' | 'Synced' | 'Failed'
export type ConfidenceLabel = 'Low' | 'Medium' | 'High'
export type FeedbackOutcome = 'Worked' | 'Failed' | 'PartiallyWorked' | 'Unknown'
export type AttemptOutcome = 'Worked' | 'Failed' | 'Useful' | 'NotUseful' | 'Unknown'
export type OutboxStatus = 'Pending' | 'Succeeded' | 'Failed' | 'Skipped'
export type MemoryState = 'Disabled' | 'Used' | 'NoRelevantMemory' | 'Unavailable'
export type EvidenceStrength = 'Strong' | 'Moderate' | 'Weak'
export type ProvenanceStatus = 'LocalVerified' | 'LocalUnverified' | 'Superseded' | 'NotFoundLocally'

export interface AnalyzeIncidentRequest {
  title?: string
  application?: string
  environment?: string
  platform?: string
  component?: string
  logText?: string
  memoryEnabled: boolean
  reference?: string
  isSynthetic?: boolean
}

export interface AttemptedStep {
  description: string
  outcome: AttemptOutcome
}

export interface FeedbackRequest {
  rootCause?: string
  resolution?: string
  outcome: FeedbackOutcome
  verifiedByHuman: boolean
  attemptedSteps: AttemptedStep[]
  environmentNotes?: string
  correctionOfFeedbackId?: string | null
}

export interface ExtractedSignature {
  kind: string
  code: string
  subject: string | null
  line: string
}

export interface Hypothesis {
  title: string
  rationale: string
  confidenceLabel: ConfidenceLabel
  supportingEvidence: string[]
  counterEvidence: string[]
}

export interface DiagnosticStep {
  order: number
  description: string
  expectedObservation: string
  safetyNote: string
  previouslyFailedIn: string | null
}

export interface RelatedIncident {
  incidentId: string | null
  reference: string
  matchReasons: string[]
  differences: string[]
  outcome: string
  verified: boolean
  memoryReference: string | null
}

export interface AnalysisResult {
  summary: string
  hypotheses: Hypothesis[]
  diagnosticSteps: DiagnosticStep[]
  relatedIncidents: RelatedIncident[]
  limitations: string[]
  needsMoreInformation: string[]
}

export interface MemoryEvidence {
  reference: string
  incidentId: string | null
  memoryId: string | null
  snippet: string
  providerScore: number | null
  provenance: ProvenanceStatus
  provenanceNote: string
  outcome: string | null
  verified: boolean
  currentFeedbackVersion: number | null
  memoryFeedbackVersion: number | null
  rootCause: string | null
  resolution: string | null
  failedAttempts: string[]
  usefulAttempts: string[]
  matchReasons: string[]
  differences: string[]
  strength: EvidenceStrength
  usedForGuidance: boolean
  exclusionReason: string | null
  influence: string | null
}

export interface Investigation {
  id: string
  incidentId: string
  provider: string
  modelId: string
  promptVersion: string
  memoryEnabled: boolean
  memoryState: MemoryState
  memoryMode: string
  memoryError: string | null
  createdAtUtc: string
  latencyMs: number
  memoryLatencyMs: number
  degraded: boolean
  degradedReason: string | null
  unsupportedCitationsRemoved: number
  result: AnalysisResult
  evidence: MemoryEvidence[]
}

export interface Feedback {
  id: string
  version: number
  submittedAtUtc: string
  rootCause: string
  resolution: string
  outcome: FeedbackOutcome
  verifiedByHuman: boolean
  attemptedSteps: AttemptedStep[]
  environmentNotes: string
  correctionOfFeedbackId: string | null
  supersededByFeedbackId: string | null
  isCurrent: boolean
}

export interface OutboxItem {
  id: string
  feedbackVersion: number
  status: OutboxStatus
  attempts: number
  lastError: string | null
  nextAttemptAtUtc: string
  completedAtUtc: string | null
}

export interface IncidentDetail {
  id: string
  reference: string
  title: string
  application: string
  environment: string
  platform: string
  component: string
  occurredAtUtc: string | null
  createdAtUtc: string
  sanitizedLog: string
  errorType: string
  errorCode: string
  fingerprint: string
  stackFrameFamily: string
  runtimeVersion: string
  summary: string
  signatures: ExtractedSignature[]
  uncertainFields: string[]
  redactionCount: number
  suspiciousInstructionCount: number
  warnings: string[]
  status: IncidentStatus
  memorySyncStatus: MemorySyncStatus
  isSynthetic: boolean
  investigations: Investigation[]
  feedback: Feedback[]
  memoryWrites: OutboxItem[]
}

export interface IncidentSummary {
  id: string
  reference: string
  title: string
  application: string
  environment: string
  component: string
  errorType: string
  errorCode: string
  fingerprint: string
  summary: string
  status: IncidentStatus
  memorySyncStatus: MemorySyncStatus
  latestOutcome: string | null
  isSynthetic: boolean
  createdAtUtc: string
}

export interface PagedResult<T> {
  items: T[]
  page: number
  pageSize: number
  total: number
}

export interface AnalyzeResponse {
  incident: IncidentDetail
  investigation: Investigation
}

export interface ComparisonMetrics {
  topHypothesis: string | null
  citedIncidents: string[]
  recalledCount: number
  usedEvidenceCount: number
  failedFixRepeatedAsPrimary: boolean
  latencyMs: number
  memoryState: MemoryState
  unsupportedCitationsRemoved: number
}

export interface CompareResponse {
  incident: IncidentDetail
  memoryOff: Investigation
  memoryOn: Investigation
  offMetrics: ComparisonMetrics
  onMetrics: ComparisonMetrics
  knownFailedAttempts: string[]
}

export interface PatternIncident {
  reference: string
  incidentId: string
  outcome: string
  verified: boolean
  rootCause: string
  resolution: string
  failedAttempts: string[]
  feedbackVersion: number
}

export interface PatternGroup {
  signature: string
  errorType: string
  errorCode: string
  count: number
  incidents: PatternIncident[]
}

export interface Reflection {
  requested: boolean
  available: boolean
  text: string | null
  label: string
  citedIncidents: string[]
  unsupportedCitations: string[]
  memoryMode: string
  latencyMs: number
  error: string | null
}

export interface InsightsResponse {
  patterns: PatternGroup[]
  reflection: Reflection
  generatedAtUtc: string
}

export interface SystemStatus {
  application: string
  version: string | null
  demoMode: boolean
  memory: {
    enabled: boolean
    mode: string
    label: string
    configured: boolean
    connected: boolean
    endpoint: string | null
    error: string | null
    availableTools: string[]
    toolMapping: { operation: string; toolName: string; parameters: string[]; requiredParameters: string[] }[]
  }
  llm: {
    configured: boolean
    provider: string
    model: string
    configuredModel: string
    label: string
    probe: { ok: boolean; error: string | null } | null
  }
  database: { provider: string; incidents: number; investigations: number; feedback: number }
  outbox: Record<OutboxStatus, number>
  serverTimeUtc: string
}

export interface DemoFixture {
  reference: string
  role: 'history' | 'probe' | string
  description: string
  title: string | null
  application: string | null
  environment: string | null
  platform: string | null
  component: string | null
  logText: string
}

export interface SeedResponse {
  created: string[]
  skipped: string[]
  memoryMode: string
}

export interface ProblemDetails {
  title?: string
  detail?: string
  status?: number
  errors?: string[]
  correlationId?: string
}
