# ResolveIQ architecture

ResolveIQ is an incident investigator that remembers what engineers verified. A new incident is sanitized and fingerprinted
deterministically, related past incidents are recalled from **Hindsight** (MCP), each recalled item is **validated against the
local incident record**, and an LLM (**Groq** by default, or optionally **Azure OpenAI**) or deterministic fallback produces hypotheses and diagnostic steps. A
post-processing guard keeps previously failed fixes from appearing as the primary recommendation. Only human-confirmed
outcomes are written back to memory, through a transactional outbox.

## Components

```mermaid
flowchart LR
  subgraph Browser
    UI[React + TS + Vite + Tailwind<br/>Investigate · History · Incident · Learning Lab · Insights · Status]
  end
  subgraph API[ASP.NET Core API · net10]
    C[Controllers<br/>validation · rate limit · ProblemDetails · correlation IDs]
    S[Application services<br/>Investigation · Feedback · Insights · Query]
    D[Deterministic pipeline<br/>LogSanitizer · Fingerprinter · LogFileValidator]
    E[MemoryEvidenceBuilder<br/>provenance + similarity validation]
    G[GuidanceGuard<br/>failed-fix demotion · citation check]
    W[MemoryOutboxWorker]
  end
  DB[(SQLite<br/>EF Core)]
  H[Hindsight Cloud MCP<br/>retain · recall · reflect]
  L[Offline simulation<br/>LocalFileMemoryService]
  Q[Groq chat completions<br/>openai/gpt-oss-120b<br/>or optional Azure OpenAI]
  R[HeuristicAnalyzer<br/>deterministic fallback]

  UI -- /api via Vite proxy --> C --> S
  S --> D
  S --> E --> DB
  S -- recall/reflect --> H
  S -. no key .-> L
  S -- JSON analysis --> Q
  S -. no key / failure .-> R
  S --> G
  S --> DB
  W -- retain (idempotent) --> H
  W -. no key .-> L
  W --> DB
```

Project references point inward: `Api → Application, Infrastructure`, `Infrastructure → Application, Domain`,
`Application → Domain`, `Domain → nothing`. The Application layer owns the ports (`IHindsightMemoryService`,
`ILlmAnalysisService`, `ICorrelationContext`); Infrastructure provides the adapters.

## Investigation pipeline

```mermaid
sequenceDiagram
  autonumber
  participant UI
  participant API as IncidentInvestigationService
  participant Mem as Memory (Hindsight / offline)
  participant DB as SQLite
  participant LLM as Groq / Azure OpenAI / Heuristic
  UI->>API: POST /api/incidents/analyze (log + metadata, memoryEnabled)
  API->>API: validate · redact secrets · normalize · fingerprint
  API->>DB: save incident (sanitized log only)
  alt memory ON
    API->>Mem: recall(signature query)
    Mem-->>API: memories (text + ids)
    API->>DB: resolve INC-references → local incident + current feedback
    API->>API: keep only human-verified, non-superseded, signature-compatible evidence
  end
  API->>LLM: incident context + validated evidence (logs marked as untrusted data)
  LLM-->>API: JSON hypotheses / steps / citations
  API->>API: parse + schema-validate (1 repair) · strip unknown citations · GuidanceGuard
  API->>DB: save investigation (model, prompt version, latency, evidence, metrics)
  API-->>UI: analysis + evidence panel + memory state
```

Key rules:

1. **Deterministic first.** Error type, code, component, stack-frame family and fingerprint come from rules
   (`Fingerprinter`), not from the LLM. Fingerprints ignore timestamps, paths, request IDs and line numbers.
2. **Memory is evidence, not instruction.** Recalled text is used only after its `INC-` reference resolves to a local
   incident whose *current* feedback is human-verified. Superseded feedback is replaced by the current version.
   Unknown references are shown as "not found locally" and never used.
3. **Signature compatibility.** `MemoryEvidenceBuilder.Compare` grades evidence Strong (same fingerprint, or same type and
   code), Moderate (same type plus component/frame, or same code) or Weak. Two *different* concrete error codes
   (for example a different missing assembly) are always Weak. Weak evidence is shown for transparency but not used.
4. **Citations are checked.** Any incident reference in LLM output that is not in the validated evidence set is removed
   and counted (`unsupportedCitationsRemoved`).
5. **Failed fixes are never silently recommended.** `GuidanceGuard` matches steps against attempts recorded as failed or
   not useful in validated evidence, flags them `Previously failed in INC-…` and moves them below other steps.
6. **Truthful states.** Memory state is `Disabled`, `Used`, `NoRelevantMemory` or `Unavailable`; LLM failures produce a
   labeled `Degraded` result from the deterministic analyzer. Offline modes are labeled in API responses and the UI.

## Learning loop and outbox

```mermaid
stateDiagram-v2
  [*] --> NotEligible: incident created
  NotEligible --> Pending: verified feedback submitted (outbox row in same transaction)
  Pending --> Synced: retain succeeded
  Pending --> Pending: transient failure → exponential backoff
  Pending --> Failed: max attempts / permanent error
  Failed --> Pending: Sync now / retry
  Synced --> Pending: correction (new feedback version)
```

- Feedback is append-only. A correction creates version *n+1* and marks the previous version superseded; history is kept.
- The outbox idempotency key is `incidentId + feedbackVersion`, and the retained narrative carries a stable
  `document_id` (`resolveiq-INC-xxxx-v<n>`), so retries do not create duplicate logical memories.
- The memory narrative includes the true outcome, failed attempts and the feedback version. Failures stay failures.
- `POST /api/incidents/{id}/memory/sync` delivers pending items immediately; the background worker
  (`OUTBOX_WORKER_ENABLED`) handles the rest.

## Data model (SQLite)

| Table | Purpose |
|---|---|
| `Incidents` | Sanitized log, metadata, fingerprint fields, status, memory sync status, `IsSynthetic` |
| `Investigations` | One row per analysis run: provider, model, prompt version, memory state/mode, latency, result + evidence JSON |
| `Feedback` | Versioned human feedback with attempted steps; `SupersededByFeedbackId`, `CorrectionOfFeedbackId` |
| `MemoryOutbox` | Pending/succeeded/failed retain operations with attempts, backoff and payload hash |

Migrations live in `ResolveIQ.Infrastructure/Persistence/Migrations` and are applied at API startup
(`dotnet ef database update` also works; see README).

## Provider adapters

| Port | Live adapter | Offline adapter |
|---|---|---|
| `IHindsightMemoryService` | `HindsightMcpMemoryService` on `McpStreamableHttpClient` (JSON-RPC 2.0, Streamable HTTP, SSE parsing, session header, bearer auth, timeouts) | `LocalFileMemoryService`: JSON file + token-overlap ranking, labeled "Offline simulation — not Hindsight" |
| `ILlmAnalysisService` | `GroqLlmAnalysisService`: OpenAI-compatible chat completions, JSON response format, one repair attempt, typed failures. With `LLM_PROVIDER=azure-openai` the same class calls Azure OpenAI (`api-key` header; key in the gitignored `.env`) | `HeuristicAnalyzer`: generic playbooks per signature plus validated evidence; never demo-specific text |

Adapter selection happens at startup from configuration. Placeholder values (`REPLACE_…`, `{bank_id}`) count as not configured.

## Future work (not built)

- Per-tenant Hindsight banks and authentication (required before any public deployment).
- LLM tool calling (the deterministic pipeline is used instead; see README trade-offs).
- Docker Compose packaging.
