# Security notes

ResolveIQ is a **hackathon demo intended for local or trusted use**. It has **no authentication**. Do not expose it publicly
or submit real production logs without first adding authentication and authorization (see "Before public deployment").

## Secrets

- Provider credentials (`HINDSIGHT_API_KEY`, `GROQ_API_KEY`, and the optional `AZURE_OPENAI_API_KEY`) are read **server-side only**, from environment variables or a
  gitignored `.env` file. The frontend never receives them. There are no `VITE_*` secrets; `VITE_API_BASE_URL` is only a URL.
- `.gitignore` excludes `.env*` (except `.env.example`), `.mcp.json`, SQLite `*.db`, `*.db-wal`, `*.db-shm`, `data/` and the offline memory file.
- Placeholder values (containing `REPLACE`, `<` or `{bank`) are treated as *not configured*, so a copied example file can never
  be sent as a real credential.
- Provider error messages are mapped to fixed, secret-free texts (401/403/402/404/429/5xx). The MCP client never logs the
  `Authorization` header. Tests assert that keys do not appear in error output.
- The optional Azure OpenAI provider (`LLM_PROVIDER=azure-openai`) sends its key in the `api-key` header (Groq uses
  `Authorization: Bearer`); the key lives only in the gitignored `.env`.
- **The Hindsight credential that was shared with the original specification must be rotated before use.** It has not been
  used or stored anywhere in this repository.
- **TODO after the hackathon: rotate the Hindsight and Azure OpenAI keys used for live verification.** They were pasted into a
  chat session; they are stored only in the gitignored `.env` (checked with `git check-ignore`) and never in source.

## Untrusted input (logs)

Logs are treated as **untrusted data**, never as instructions.

| Control | Implementation |
|---|---|
| Upload type | `.log` / `.txt` only; binary content (NUL bytes / invalid UTF-8) rejected (`LogFileValidator`) |
| Size | 1 MiB per log (pasted or uploaded); request body limit 2 MiB; lines truncated at 2,000 chars; stored text capped at 200,000 chars; LLM excerpt capped at 12,000 chars |
| Redaction (best effort, before persistence **and** before any provider call) | Bearer tokens, JWTs, `password=` / `pwd=` / `secret=` / `api_key=` / `token=` style pairs, connection-string credentials, URL user:password, known key formats (`gsk_`, `sk-`, `AKIA`, `ghp_`, `xox*-`, `hsk_`), e-mail addresses, national-ID-like numbers. The UI shows the redaction count and a warning |
| Control characters | ANSI escapes and control characters stripped |
| Prompt injection | Suspicious phrases ("ignore previous instructions", "reveal the system prompt", …) are counted and flagged. The LLM prompt delimits the log as data and instructs the model never to follow it. The model has **no tools that act**: no shell execution, no destructive Hindsight calls |

## Memory as evidence, not instructions

- Only `retain`, `recall` and `reflect` are allowlisted; user input can never choose an MCP tool name.
- Recalled text is never trusted directly. Each item is resolved to a local incident by its `INC-` reference, and only the
  incident's **current, human-verified** feedback with a compatible signature can guide recommendations.
- LLM citations of incidents that were not provided as evidence are removed and counted ("unsupported citations").
  Insights reflection text replaces unknown references with `[unverified reference]`.
- Only human-verified feedback is retained. Corrections supersede earlier versions, and superseded answers are never shown as current.

## Availability and abuse

- Fixed-window rate limit on analyze, upload, reanalyze, compare and lab endpoints: `ANALYZE_RATE_LIMIT_PER_MINUTE` (default 30) per client IP.
- Provider calls use HTTPS with timeouts (Hindsight 30 s, Groq 45 s plus retry budget) and honor request cancellation.
- Memory writes go through a transactional outbox with bounded retries (5 attempts) and idempotency keys.
- `POST /api/demo/reset` and `/api/demo/seed` require `DEMO_MODE=true`; reset additionally accepts **loopback callers only**.
  Reset clears local SQLite data and the offline file and **never** deletes Hindsight bank contents.
- CORS allows only the configured origins (`CORS_ORIGINS`, default the local Vite dev server).

## Data

- All demo fixtures and evaluation scenarios are **synthetic** and labeled as such in the UI and in retained memories (`synthetic` tag).
- SQLite lives in `backend/src/ResolveIQ.Api/data/` (or `RESOLVEIQ_DATA_DIR`), outside any static web root, and is gitignored.

## Before public deployment

1. Add authentication (e.g. Entra ID / OIDC) and per-team authorization on all incident, memory and insight endpoints.
2. Disable `DEMO_MODE`; restrict Swagger.
3. Put the API behind HTTPS with forwarded-header handling so rate limiting keys on the real client IP.
4. Use a secret store (e.g. Key Vault) instead of `.env`, and a dedicated Hindsight bank per tenant.
5. Review redaction rules against your own log formats; automated redaction is best effort.
