# Hindsight MCP tool mapping

> **Status: VERIFIED LIVE (2026-12-17)** against Hindsight Cloud (`hindsight-mcp-server` 1.3.0) with a dedicated demo bank
> `resolveiq-demo`. `initialize`, `tools/list`, `sync_retain`, `recall` and `reflect` were exercised end to end, including
> recall after an API restart. This document records (a) what the public documentation says, (b) how the adapter discovers
> and maps tools at runtime, (c) the completed live checklist, and (d) the observed live schemas (section 6, property names only).

## 1. Connection

| Item | Value |
|---|---|
| Transport | MCP Streamable HTTP (JSON-RPC 2.0), `Accept: application/json, text/event-stream`. Live responses arrive as SSE (`event: message` / `data:` lines) |
| URL | Single-bank: `HINDSIGHT_MCP_URL=https://api.hindsight.ai/mcp/<bank_id>/` (verified with bank `resolveiq-demo`) |
| Auth | `Authorization: Bearer <HINDSIGHT_API_KEY>` (server-side only; never sent to the browser) |
| Session | `Mcp-Session-Id` header captured from `initialize` and echoed on later calls; re-initialized on 404 |
| Timeouts | HTTP timeout 30 s (`HindsightOptions.TimeoutSeconds`). A failed recall/reflect is reported as memory *unavailable* (no silent retry); retain is retried by the outbox with backoff and made idempotent by `document_id` |
| Implementation | `backend/src/ResolveIQ.Infrastructure/Hindsight/McpStreamableHttpClient.cs` (no MCP SDK dependency) |

## 2. Documented tools (https://docs.hindsight.ai/cloud/mcp/, consulted during implementation)

Single-bank mode documents 27 tools. Core memory: **`retain`** ("store information… supports tags, metadata, document
association"), **`recall`** ("search memories with natural language… budget, type/tag filters"), **`reflect`** ("AI-powered
answers using your memories as context"). It also lists mental-model, directive, memory-browsing, document, operation,
tag and bank-management tools, including destructive ones (`delete_memory`, `delete_document`, `clear_memories`, `delete_bank`).
**Argument schemas are not published on that page**, so the adapter reads them from `tools/list` at runtime.

Live, the single-bank endpoint exposed **37 tools** (server version 1.3.0), including **`sync_retain`**, a blocking variant of
`retain`. `retain` is asynchronous (queued), so ResolveIQ prefers `sync_retain`: when it returns, the memory is stored, and an
outbox `Succeeded` state therefore means the write is durable. The bank itself was created through the multi-bank endpoint
(`https://api.hindsight.ai/mcp/`) with the `create_bank` tool; `list_banks` initially returned 0 banks.

## 3. How the adapter maps operations (code: `HindsightMcpMemoryService`)

ResolveIQ uses only an **allowlist of three operations**: `retain`, `recall`, `reflect`. User input can never choose a tool
name, and no destructive tool is ever called (demo reset clears only local SQLite and the offline file).

**Tool resolution** (`HindsightMcpMemoryService.FindTool`): a preferred name from the `PreferredToolNames` map first
(retain → `sync_retain`, recall → `recall`, reflect → `reflect`), then an exact (case-insensitive) name match, otherwise a
tool whose name ends in `_<op>` or `.<op>`.
A missing tool surfaces on **System status** as "Required MCP tools not found: …", and that operation reports memory as
*unavailable*. It never pretends to succeed.

**Argument mapping (schema-driven):**

| Operation | Field | Chosen from `inputSchema.properties` (first match) | Fallback |
|---|---|---|---|
| retain | narrative | `content`, `text`, `memory`, `input`, `data` | first required string property; otherwise error |
| retain | stable id | `document_id`, `documentId`, `doc_id` → `resolveiq-<INC>-v<feedbackVersion>` | omitted |
| retain | extras | `context`, `tags` (array or comma string), `metadata` (object), `timestamp`, set only if present | omitted |
| recall | query | `query`, `question`, `q`, `text`, `prompt`, `input` | first required string, else `query` |
| recall | limit | `max_results`, `limit`, `top_k`, `k`, `max_memories`, `n` | omitted (the live schema has none of these, so no limit is sent) |
| reflect | query | as recall | `query` |

Property types are detected from `type` **and** from `anyOf`/`oneOf` declarations. Live verification found that the real
schema declares `tags` and `metadata` as nullable unions (`anyOf: [array|object, null]`); the original type check ignored
these, so tags and metadata were silently dropped. `IsType` now inspects `anyOf`/`oneOf`; the real schema shape is covered
by the unit test `Live_hindsight_schema_maps_nullable_tags_and_metadata_and_prefers_sync_retain`.

**Result normalization:** `structuredContent` if present, otherwise text content parsed as JSON when possible. Arrays are
read from `results`, `memories`, `items`, `facts`, `data` or `matches`. Text comes from typical keys (`text`, `content`,
`memory`…); ids from `id`, `memory_id`, `document_id`…; scores from `score`, `relevance`, `similarity`, `rank_score`. Plain
text is accepted as a single memory. MCP `isError: true` and JSON-RPC errors are failures. HTTP 401/403/402/404/429/5xx map to
specific, secret-free messages.

**Trust boundary:** recalled text is never trusted directly. `MemoryEvidenceBuilder` extracts `INC-` references and the
`Feedback version`, resolves them against SQLite, and uses an item only when the local incident's *current* feedback is
human-verified and its signature is compatible.

Hindsight performs **fact extraction**: live `recall` returns rewritten facts (for example "Resolved INC-1042 by setting ADODB
reference to Copy Local=true…") with UUID memory ids, not the raw retained narrative. Provenance resolution still works because
the facts keep the `INC-` references, and the local feedback version check is done against SQLite.

## 4. Retained narrative format

```text
ResolveIQ incident: INC-1042
Title: OrderService fails at startup: could not load ADODB
Data: synthetic demo incident
Application: OrderService
Component: startup
Environment: …; Platform: …
Fingerprint: FileNotFoundException|ADODB|startup
Error type: FileNotFoundException; Error code: ADODB
Observed: …
Attempted: Restart the OrderService application pool / service (did not fix); Enable assembly binding log … (useful); …
Verified root cause: …
Verified resolution: …
Outcome: Worked; confirmed by engineer.
Status: verified
Correction: supersedes feedback version 1 (…)          # only for corrections
Caveats: Do not assume the same fix applies on other framework versions or environments without checking.
Feedback version: 2
```

Tags (when the schema has `tags`): `resolveiq`, `incident:<ref>`, `status:<verified|failed|superseded|unresolved>`,
`error-type:<type>`, `error-code:<code>`, `component:<c>`, `synthetic`.

## 5. Live verification checklist (completed 2026-12-17)

1. [x] Key and bank URL in `.env` (gitignored); **System status → Check connections** reports connected.
2. [x] `initialize` + `tools/list` succeed; retain → `sync_retain`, recall → `recall`, reflect → `reflect`. Property names
   recorded in section 6 (no keys, no bank contents).
3. [x] The real schema differed (nullable `anyOf` tags/metadata, no max-results parameter); the adapter was fixed and a unit
   test with the real schema shape was added (section 3).
4. [x] `pwsh ./demo/seed-demo.ps1 -Reset` in live mode → 3 outbox items `Succeeded`.
5. [x] INC-1043 with memory ON → memory state `Used`, mode live; INC-1042 (Strong, LocalVerified) used for guidance, the failed
   restart demoted, INC-2041 (Weak) excluded. Memory latency ~0.8–3 s. Memory OFF re-analysis → `Disabled`, 0 evidence.
6. [x] After an API restart, a new incident INC-9001 recalled INC-1042 (Strong): persistence across restarts verified (first
   call ~5 s including MCP `initialize`).
7. [x] Insights → **Reflect with memory** returned a real Hindsight synthesis covering INC-2041 and INC-1042.
8. [x] `eval/run-eval.ps1` run live against the dedicated demo bank (see `docs/EVALUATION.md`). Records are tagged `resolveiq` +
   `synthetic`; bank-wide cleanup is intentionally not automated.

**Bank contents:** synthetic demo incidents only (tagged `resolveiq` + `synthetic`): INC-1042, INC-2041 (v1 and corrected v2),
and the evaluation histories INC-5401, INC-5501, INC-5601, INC-5701, INC-5801.

## 6. Observed live schema (property names only)

Server `hindsight-mcp-server` 1.3.0, single-bank endpoint, 37 tools. Only the three tools ResolveIQ calls are listed.

| Tool | Required | Optional (defaults where shown by the schema) |
|---|---|---|
| `sync_retain` (used for retain) | `content` | `context` (default `"general"`), `timestamp`, `tags` (`anyOf` [array, null]), `metadata` (`anyOf` [object of string values, null]), `document_id`, `strategy` |
| `retain` (not used: asynchronous) | `content` | as `sync_retain`, plus `update_mode` |
| `recall` | `query` | `max_tokens` (default 4096), `budget` (default `"high"`), `types`, `prefer_observations`, `tags`, `tags_match` (`any` / `all` / `any_strict` / `all_strict` / `exact`), `tag_groups`, `query_timestamp`, `min_scores`, `temporal_window`, `rerank`, `include_chunks`, `include_entities`, `include_source_facts`, and others. **No max-results parameter** (ResolveIQ omits the limit) |
| `reflect` | `query` | `context`, `budget` (default `"low"`), `max_tokens`, `response_schema`, `tags`, `tags_match`, `apply_all_directives`, `include_based_on`, `include_trace` |
