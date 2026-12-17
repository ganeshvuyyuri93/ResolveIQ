# ResolveIQ

**An incident investigator that learns from verified resolutions.**

When an engineer resolves an incident and confirms what worked (and what did *not*), ResolveIQ retains it in
**Hindsight** memory over MCP. The next time a similar failure appears, it recalls that experience, explains **why it
matched and what differs**, puts the verified fix first, and flags previously failed fixes so nobody repeats them.
Analysis is done by **Groq** (`openai/gpt-oss-120b`) by default, or optionally by **Azure OpenAI** (Azure AI Foundry), with
structured, citation-checked output.

> All incidents, logs and scenarios in this repository are **synthetic**. They do not come from any real company, customer or system.

> **Current verification status:** **live Hindsight is verified** (retain via `sync_retain`, recall, reflect, and recall after an
> API restart) against a dedicated demo bank, and **live LLM analysis is verified** with Azure OpenAI `gpt-4.1-mini`. The
> fully live evaluation ran with 0 degraded runs. The Groq path is implemented and tested against stub servers, but the Groq
> key provided was expired, so Groq has not been run live. Without keys the app runs in a labeled **offline mode** (local
> memory simulation + deterministic heuristics). See [IMPLEMENTATION_STATUS.md](IMPLEMENTATION_STATUS.md).

## Features

- **Investigate**: paste or upload a `.log`/`.txt` file (1 MiB max). Secrets are redacted, a stable fingerprint is computed
  (ignoring timestamps, paths, request IDs and line numbers), and the result shows hypotheses, ordered steps, questions and
  limitations. Observed facts are kept separate from model guesses.
- **Confirm & Remember**: human-verified feedback (outcome, root cause, resolution, attempted steps with *worked / did not fix /
  useful*) is retained in memory through an outbox with retries and idempotency. Sync state is visible on every incident.
- **Evidence panel**: each recalled memory is verified against the local database, with match reasons, differences,
  strength (Strong/Moderate/Weak) and provenance. Only verified, current, compatible evidence can guide recommendations.
- **Corrections**: engineers can correct earlier feedback; superseded answers are never presented as current.
- **Learning Lab**: the same log analyzed with memory OFF vs ON, side by side.
- **Insights**: recurring signatures from SQLite plus a Hindsight `reflect` synthesis; unverified references are marked.
- **System status**: provider modes, live MCP tool mapping, outbox health, demo seeding.

## Architecture

```mermaid
flowchart LR
  UI[React + Vite UI] -->|REST /api| API[ASP.NET Core API]
  API --> APP[Application services]
  APP --> DB[(SQLite / EF Core)]
  APP -->|recall / reflect| MEM{{IMemoryService}}
  APP -->|analyze| LLM{{ILlmAnalysisService}}
  APP -->|enqueue| OUT[(Memory outbox)]
  OUT -->|retain, retried| MEM
  MEM --> HS[Hindsight Cloud MCP]
  MEM -.offline.-> LF[Local file simulation]
  LLM --> GQ[Groq or Azure OpenAI chat completions]
  LLM -.offline.-> HX[Heuristic analyzer]
```

Clean architecture: `Domain` → `Application` (pipeline, rules, ports) → `Infrastructure` (EF Core, Hindsight MCP client,
Groq / Azure OpenAI client, offline adapters) → `Api`. Details, sequence diagrams and the data model are in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

```
backend/   ResolveIQ.sln, src/{Domain,Application,Infrastructure,Api}, tests/{UnitTests,IntegrationTests}
frontend/  React 18 + TypeScript + Vite + Tailwind; vitest
demo/      fixtures (synthetic INC-1042/1043/2041/3041), seed-demo.ps1, run-demo.md
eval/      scenarios.json (10 synthetic scenarios), run-eval.ps1, results/ (generated, gitignored)
docs/      ARCHITECTURE, SECURITY, EVALUATION, DEMO_SCRIPT, HINDSIGHT_TOOL_MAPPING, SUBMISSION_CHECKLIST
```

## Setup

**Prerequisites (tested):** .NET SDK 10.0.x, Node.js 20.x with npm 10, PowerShell 7 (for the demo and eval scripts). Docker is not required.

```powershell
# 1. Configuration (optional: without keys the app runs in labeled offline mode)
Copy-Item .env.example .env     # then edit .env; it is gitignored

# 2. Backend: http://localhost:5080 (Swagger at /swagger, health at /health)
cd backend
dotnet restore
dotnet tool restore             # provides dotnet-ef 10.0.16
dotnet ef database update --project src/ResolveIQ.Infrastructure --startup-project src/ResolveIQ.Api   # optional: migrations also run at startup
dotnet run --project src/ResolveIQ.Api

# 3. Frontend (second terminal): http://localhost:5173, proxies /api to :5080
cd frontend
npm install
npm run dev
```

**Verification:**

```powershell
dotnet test backend/ResolveIQ.sln     # 75 tests (59 unit + 16 integration)
cd frontend
npm run lint
npm run test -- --run                 # 9 tests
npm run build
```

`backend/nuget.config` and `frontend/.npmrc` pin the public nuget.org and npm registries, so restore does not depend on
machine-level private feeds.

### Configuration

| Variable | Purpose | Default |
|---|---|---|
| `HINDSIGHT_MCP_URL` | `https://api.hindsight.ai/mcp/<bank_id>/` | unset → offline memory simulation |
| `HINDSIGHT_API_KEY` | Hindsight API key (server-side only) | unset |
| `GROQ_API_KEY` | Groq key (server-side only) | unset → offline heuristics |
| `GROQ_MODEL` / `GROQ_BASE_URL` | Model and endpoint | `openai/gpt-oss-120b` / `https://api.groq.com/openai/v1` |
| `LLM_PROVIDER` | `groq` or `azure-openai` | `groq` |
| `AZURE_OPENAI_ENDPOINT` | Azure resource root, an `/openai/v1` URL, or a full deployment chat-completions URL | unset |
| `AZURE_OPENAI_API_KEY` | Azure OpenAI key (server-side only, sent as the `api-key` header) | unset |
| `AZURE_OPENAI_DEPLOYMENT` | Deployment name (also sent as `model` on the v1 API) | unset (`.env.example`: `gpt-4.1-mini`) |
| `AZURE_OPENAI_API_VERSION` | Only for classic deployment URLs | `2024-10-21` |
| `MEMORY_ENABLED` | Global memory switch | `true` |
| `DEMO_MODE` | Enables seed/reset endpoints (reset is localhost only) | `true` |
| `OUTBOX_WORKER_ENABLED` | Background retain delivery | `true` |
| `ANALYZE_RATE_LIMIT_PER_MINUTE` | Per-IP limit on analysis endpoints | `30` |
| `CORS_ORIGINS` | Allowed UI origins | `http://localhost:5173,http://127.0.0.1:5173` |
| `RESOLVEIQ_DATA_DIR` / `RESOLVEIQ_DB` | SQLite location | `backend/src/ResolveIQ.Api/data/resolveiq.db` |

The API loads `.env` from the working directory or up to five parent directories, and never overrides variables that are
already set. Placeholder values are treated as *not configured*.

### Offline mode

Without keys, **System status** shows `Offline simulation — not Hindsight` and `Offline deterministic heuristics — no LLM`,
and memory badges read "Remembered (offline simulation)". Everything else (outbox, verification, corrections, comparison,
evaluation) runs on the same code path, so the app is fully demoable and testable without credentials. Offline results are
never presented as Hindsight or LLM results.

### Optional Azure OpenAI provider

Groq remains the default. With `LLM_PROVIDER=azure-openai`, the same client (`GroqLlmAnalysisService`), prompts, JSON
validation, single repair attempt, citation verification and deterministic fallback are used against Azure OpenAI chat
completions. A resource root endpoint maps to `{root}/openai/v1/chat/completions` with `model = <deployment>`; a classic
`…/openai/deployments/{name}/chat/completions?api-version=…` URL is also accepted. Authentication uses the `api-key` header
(Groq uses `Authorization: Bearer`). Azure 403 responses that mention quota are reported as *rate limited*, not as rejected
credentials. System status shows, for example, `Azure OpenAI (gpt-4.1-mini)`.

## How Hindsight is used

| Operation | When | What |
|---|---|---|
| `retain` | After an engineer submits **verified** feedback (via outbox) | Live, the blocking `sync_retain` tool is used (plain `retain` is queued), so outbox success means the memory is stored. A factual narrative: signature, observed facts, attempted steps with outcomes, verified root cause and resolution, correction note, caveats. `document_id = resolveiq-<INC>-v<version>`; tags such as `incident:<ref>`, `status:verified` and `synthetic` |
| `recall` | On analysis with memory ON | Query built from the redacted signature (error type, code, component, top frames, summary) |
| `reflect` | Insights → "Reflect with memory" | Pattern synthesis over recurring incidents |

The adapter is a minimal MCP Streamable HTTP client. It discovers tools with `tools/list`, maps arguments from the live
input schemas, and only ever calls these three tools. Recalled text is treated as **evidence, not instructions**: it is
accepted only if it resolves to a local incident whose *current* feedback is human-verified and whose signature is compatible.
Full details, the live schemas and the completed verification checklist are in [docs/HINDSIGHT_TOOL_MAPPING.md](docs/HINDSIGHT_TOOL_MAPPING.md).

**Evidence of live Hindsight usage (2026-12-17, bank `resolveiq-demo`, synthetic data only):**

- System status → Check connections: connected to `hindsight-mcp-server` 1.3.0; retain → `sync_retain`, recall → `recall`,
  reflect → `reflect`.
- `seed-demo.ps1 -Reset` in live mode: 3 outbox items `Succeeded`.
- INC-1043, memory ON: memory state `Used`; INC-1042 (Strong, locally verified) guides the steps, the failed restart is demoted,
  INC-2041 (Weak) is excluded. Memory latency ~0.8–3 s. Memory OFF: `Disabled`, no evidence.
- After an API restart, a new incident (INC-9001) recalled INC-1042 as Strong evidence: memory persists across restarts.
- Insights → Reflect with memory returned a real Hindsight synthesis covering INC-2041 and INC-1042.
- With Azure OpenAI `gpt-4.1-mini`, INC-1043 analysis (not degraded, ~7.2 s end to end, memory ~3.1 s) ranked "Missing ADODB
  Primary Interop Assembly in Deployment Bin Folder" (High) first, cited INC-1042 with counter-evidence about OS/.NET version
  differences, started with a read-only Fusion log step, and flagged and ignored the prompt-injection line embedded in the log.
- Live verification found and fixed a real adapter bug: nullable (`anyOf`) `tags`/`metadata` schemas were being dropped.

Screenshots are still to be added.

## Demo

- Operator runbook: [demo/run-demo.md](demo/run-demo.md). Quick seed: `pwsh ./demo/seed-demo.ps1 -Reset`
- 2–3 minute talk track: [docs/DEMO_SCRIPT.md](docs/DEMO_SCRIPT.md)

Story: INC-1043 (ADODB startup failure) is analyzed with memory OFF (generic), then ON. ResolveIQ recalls the verified INC-1042
fix and demotes the restart that previously failed. INC-2041 demonstrates a correction; INC-3041 (DNS) is a negative control.

## Evaluation

Ten labeled synthetic scenarios (7 positives, 3 negative controls), run with `eval/run-eval.ps1`. **Fully live** run
(Hindsight Cloud + Azure OpenAI `gpt-4.1-mini`, 0 degraded runs), with the earlier offline run for comparison:

| Metric | Live OFF | Live ON | Offline OFF | Offline ON |
|---|---|---|---|---|
| Correct root cause in top 3 | 6/10 | 10/10 | 4/10 | 9/10 |
| Correct historical incident cited | 0/7 | 7/7 | 0/7 | 7/7 |
| No citation on negative controls | 3/3 | 3/3 | 3/3 | 3/3 |
| Incorrect citations | 0 | 0 | 0 | 0 |
| Unsupported memory citations | 0 | 0 | 0 | 0 |
| Median latency (ms) | 4155 | 4671 | 0 | 4 |

The first offline run exposed a real bug: a same-type, different-assembly hard negative was cited. It was fixed and covered by a test.
The methodology, all metrics, a live-Hindsight-only run, failures and caveats are in [docs/EVALUATION.md](docs/EVALUATION.md).
These are 10 synthetic scenarios written by the team: a regression check, not a benchmark.

## Trade-offs

- **SQLite + outbox** instead of a queue: simple to run locally, with durable and idempotent memory writes. Not built for multi-instance scale.
- **Local verification of every recalled memory** reduces what memory can contribute (unknown or unverified items are shown but
  never guide steps), in exchange for no hallucinated provenance.
- **Schema-driven MCP argument mapping** instead of hard-coded argument names, because Hindsight's argument schemas are not
  published; the cost is a heuristic mapping that must be checked against the live schema (done; it caught the nullable `anyOf` bug).
- **Hand-written MCP client** (JSON-RPC over Streamable HTTP) instead of an SDK: fewer dependencies and full control of
  errors and secrets, but it implements only what ResolveIQ needs.
- **Deterministic offline analyzer**: keeps the demo and tests deterministic without keys; its playbooks are generic
  (e.g. there is no NullReference rule) and it is not an LLM.
- **No authentication**: acceptable only for local demos. See below.

## Security

Secrets are server-side only, logs are redacted before storage and before any provider call, uploads are validated, logs and
memories are treated as untrusted data, analysis endpoints are rate-limited, and destructive Hindsight tools are never called.
There is **no authentication**: do not deploy publicly as is. See [docs/SECURITY.md](docs/SECURITY.md).

## Status and submission

- Progress, commands and test results: [IMPLEMENTATION_STATUS.md](IMPLEMENTATION_STATUS.md)
- Submission items: [docs/SUBMISSION_CHECKLIST.md](docs/SUBMISSION_CHECKLIST.md)
