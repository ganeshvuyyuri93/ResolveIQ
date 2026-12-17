# Submission checklist

Status as of the last implementation session. `[x]` items are done and verifiable in this repository; `[ ]` items need
the team, credentials or an external account. Do not tick an item without evidence.

## Repository

- [x] Source code: backend (`backend/ResolveIQ.sln`), frontend (`frontend/`), eval harness (`eval/`), demo scripts (`demo/`)
- [x] README with architecture, setup, trade-offs, security, demo and Hindsight usage
- [x] `docs/ARCHITECTURE.md` (Mermaid diagrams), `docs/SECURITY.md`, `docs/EVALUATION.md`, `docs/DEMO_SCRIPT.md`, `docs/HINDSIGHT_TOOL_MAPPING.md`
- [x] `.env.example` with placeholders only; `.gitignore` covers `.env`, SQLite DB/WAL files and local memory
- [x] Backend tests and frontend lint/test/build pass locally (see `IMPLEMENTATION_STATUS.md`)
- [ ] Repository pushed to GitHub (`ganeshvuyyuri93/ResolveIQ`); verify `git log -p` contains no secrets before pushing
- [ ] License chosen and added
- [ ] Screenshots captured in **live** mode (System status showing `Hindsight Cloud (MCP)` and the live LLM provider) and added to the README

## Hindsight

- [x] Hindsight API key and dedicated bank (`resolveiq-demo`) configured in `.env` (gitignored, never committed)
- [ ] Rotate the Hindsight and Azure OpenAI keys after the hackathon (they were shared in chat)
- [x] Live `tools/list` captured in `docs/HINDSIGHT_TOOL_MAPPING.md` section 6
- [x] Live smoke tests (spec section 12): retain (`sync_retain`) → recall → reflect; recall after API restart (INC-9001 recalled INC-1042)
- [x] `eval/run-eval.ps1` re-run against the dedicated bank with a live LLM (Azure OpenAI `gpt-4.1-mini`, 0 degraded); results added to `docs/EVALUATION.md` next to the offline run
- [ ] Optional: live Groq run (the Groq key provided was expired)
- [x] Hindsight explanation written: README "How Hindsight is used" and `docs/HINDSIGHT_TOOL_MAPPING.md`

## Demo

- [ ] Live demo URL (if required). The app has no authentication: deploy only with auth added, or demo locally (see `docs/SECURITY.md`)
- [ ] Demo video (2–3 minutes) recorded following `docs/DEMO_SCRIPT.md`, in live mode, with no secrets on screen (check the terminal and the `.env` editor tab)
- [ ] Rehearsed with `demo/run-demo.md` on the presentation machine

## Per-member content deliverables

The organizer's content guide was not available during implementation. Copy its exact requirements here and track them per member.

| Member | Article / blog | Social post | Video | Other |
|---|---|---|---|---|
| _name_ | [ ] | [ ] | [ ] | [ ] |
| _name_ | [ ] | [ ] | [ ] | [ ] |

## Tooling disclosure

- **Band AI desktop:** not used in the implementation sessions recorded here. There is no evidence of its use, so do not claim it.
  If team members use it later, record what for and when.
- **GitHub Copilot:** used as the coding agent to implement the specification.
- **Hindsight:** verified live (retain via `sync_retain`, recall, reflect, recall after restart) against a dedicated demo bank.
- **LLM:** verified live with Azure OpenAI `gpt-4.1-mini` (Azure AI Foundry), an optional provider added because the Groq key
  provided was expired. The Groq adapter (default) is tested against stub servers only.
