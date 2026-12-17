# ResolveIQ — Implementation Status

_Last updated: 2026-12-17, after live verification. All six phases are implemented. **Live Hindsight** (retain via
`sync_retain`, recall, reflect, persistence across restarts) and **live LLM analysis** (Azure OpenAI `gpt-4.1-mini`) are
verified, and the evaluation has been run fully live. Groq has not been run live (the key provided was expired)._

## Environment
- OS: Windows; .NET SDK 10.0.303 (target `net10.0`); Node 20.17.0 / npm 10.8.2; PowerShell 7.6. Docker not installed or required.
- NuGet: repo-local `backend/nuget.config` uses nuget.org only (machine-level corporate feeds needed interactive auth and hung restore).
- npm: repo-local `frontend/.npmrc` points to the public registry (the machine-level registry token was expired, E401).
- EF CLI: `backend/dotnet-tools.json` provides `dotnet-ef` 10.0.16 (`dotnet tool restore`). Migrations also apply at API startup.

## Phases
- [x] **Phase 1: Foundation.** Solution (Domain/Application/Infrastructure/Api + unit and integration tests), EF Core SQLite
  model and `InitialCreate` migration, `/health`, Swagger at `/swagger`, React + Vite + Tailwind app, `.gitignore`, README.
- [x] **Phase 2: Incident pipeline.** Log sanitizer (redaction, truncation, control characters, injection flagging),
  fingerprinting, signature extraction, paste and upload validation, incident CRUD, Investigate and History UI.
- [x] **Phase 3: Hindsight memory.** MCP Streamable HTTP client (initialize, session, `tools/list` pagination, `tools/call`),
  schema-driven retain/recall/reflect adapter, labeled offline file adapter, feedback versioning and corrections, outbox
  (retries, idempotency, visible sync state), evidence builder with local provenance verification, evidence panel.
  _Verified live against `hindsight-mcp-server` 1.3.0 (bank `resolveiq-demo`); tool names and schemas recorded in
  `docs/HINDSIGHT_TOOL_MAPPING.md` section 6. Live verification found a bug (nullable `anyOf` `tags`/`metadata` were dropped),
  fixed in `IsType`; retain now prefers the blocking `sync_retain` tool (`PreferredToolNames` in `FindTool`)._
- [x] **Phase 4: Groq intelligence.** Versioned prompt templates, JSON-schema structured output, parser and validator
  (malformed JSON, unknown citations removed), retries and backoff, error classification, labeled heuristic fallback, provider status.
  _Added an optional **Azure OpenAI** provider (`LLM_PROVIDER=azure-openai`, `api-key` header) on the same client, prompts,
  validation, repair and fallback; Azure 403 "quota" responses map to rate limited. Verified live with `gpt-4.1-mini` on an
  Azure AI Foundry resource. Groq remains the default; the Groq key provided was expired (401) and an xAI key had no credits (403)._
- [x] **Phase 5: Learning and demo.** Reanalyze OFF/ON, Learning Lab comparison, corrections, Insights (recurring + reflect),
  synthetic fixtures (INC-1042/1043/2041/3041 + correction), demo seed/reset, `demo/seed-demo.ps1`, `demo/run-demo.md`.
- [x] **Phase 6: Quality and submission.** Evaluation harness and real offline results, a bug found by the evaluation and fixed
  (same type with a different error code is now Weak evidence), docs (ARCHITECTURE, SECURITY, EVALUATION, DEMO_SCRIPT,
  HINDSIGHT_TOOL_MAPPING, SUBMISSION_CHECKLIST), README. Live evaluation results added to `docs/EVALUATION.md`;
  `run-eval.ps1` now records `providerUsed`/`degradedReason` per run and prints configured vs actually used analysis.
  _Live-mode screenshots still to be captured._

## Latest verification (this session)

| Check | Command | Result |
|---|---|---|
| Backend tests | `dotnet test backend/ResolveIQ.sln` | **75/75 passed** (59 unit, 16 integration) |
| Frontend lint | `cd frontend; npm run lint` | clean |
| Frontend tests | `npm run test -- --run` | **9/9 passed** |
| Frontend build | `npm run build` | success (JS 223 kB, gzip 69 kB); frontend unchanged since |
| EF CLI | `dotnet tool restore; dotnet ef database update --project src/ResolveIQ.Infrastructure --startup-project src/ResolveIQ.Api` | applies to the same DB as runtime (`src/ResolveIQ.Api/data/resolveiq.db`) |
| API + UI smoke | `dotnet run --project src/ResolveIQ.Api`, `npm run dev`, browser walkthrough | Investigate, feedback, sync, OFF/ON compare, Insights and Status work offline |
| Demo seed | `pwsh demo/seed-demo.ps1 -Reset` | INC-1042, INC-2041 created; 3 outbox items Succeeded |
| Evaluation | `pwsh eval/run-eval.ps1` | Offline: root cause top-3 OFF 4/10, ON 9/10; correct citation ON 7/7; negatives 3/3; 0 wrong citations. See `docs/EVALUATION.md` |
| Live Hindsight smoke | System status, `seed-demo.ps1 -Reset`, INC-1043 OFF/ON, API restart, Insights reflect | Connected (37 tools); 3 outbox items Succeeded; INC-1043 memory `Used` citing INC-1042 (Strong), failed restart demoted, INC-2041 (Weak) excluded; after restart INC-9001 recalled INC-1042; reflect returned a real synthesis |
| Live LLM | INC-1043 with `LLM_PROVIDER=azure-openai` | `gpt-4.1-mini`, not degraded, ~7.2 s (memory ~3.1 s); cites INC-1042; injection line flagged and ignored |
| Live evaluation | `pwsh eval/run-eval.ps1 -OutDir eval/results/live` | Hindsight + Azure OpenAI, 0 degraded: root cause OFF 6/10, ON 10/10; citation ON 7/7; negatives 3/3; 0 wrong; median 4155 / 4671 ms |

## Definition of done (spec section 16)
- [x] Fresh clone starts locally with documented commands
- [x] Without keys: clearly labeled offline mode, tests pass
- [x] With keys: actual LLM analysis (Azure OpenAI `gpt-4.1-mini`) and Hindsight retain/recall/reflect, verified live. Groq not run live (expired key)
- [x] Memory survives restart and changes guidance: verified offline and live (INC-9001 recalled INC-1042 after an API restart)
- [x] Memory-backed claims link to real stored incidents; superseded corrections not shown as current
- [x] Failed attempted fixes visible and demoted, never recommended as successful
- [x] No dead controls or fabricated statuses (statuses come from the API; offline labeled)
- [x] Tests and frontend production build pass
- [x] No secrets in source (only placeholders in `.env.example`; `.env` confirmed ignored with `git check-ignore`); verify history before pushing
- [x] README with architecture, setup, trade-offs, security and demo. Hindsight usage and live evidence described; screenshots pending

## Known limitations
- Offline heuristic analyzer has no NullReference rule (evaluation scenario S09 fails in both offline modes; the live LLM passes it).
- The "failed action as step #1" metric did not discriminate offline or live (0/7 in both modes).
- Hindsight `recall` returns extracted facts, not the retained narrative; provenance relies on the `INC-` references in those facts.
- No authentication; local or trusted use only (`docs/SECURITY.md`).
- Band AI desktop was not used; documented in `docs/SUBMISSION_CHECKLIST.md`.

## Blockers / next actions
1. **Rotate the Hindsight and Azure OpenAI keys after the hackathon** (they were shared in chat during the session; they are
   stored only in the gitignored `.env`).
2. Optional: run Groq live with a valid key (current key expired).
3. Capture live-mode screenshots for the README and record the demo video.
