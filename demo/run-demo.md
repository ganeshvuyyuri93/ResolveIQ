# Running the ResolveIQ demo

Operator checklist. The judge-facing talk track is in [docs/DEMO_SCRIPT.md](../docs/DEMO_SCRIPT.md).
All demo data is **synthetic**: no real company, customer or production data.

## 1. Start the app

```powershell
# Terminal 1: API on http://localhost:5080 (applies migrations at startup)
cd backend
dotnet run --project src/ResolveIQ.Api

# Terminal 2: UI on http://localhost:5173 (proxies /api to the API)
cd frontend
npm install
npm run dev
```

Open **System status** and confirm the mode you intend to show:

| Card | Live demo | Offline rehearsal |
|---|---|---|
| Memory | `Hindsight Cloud (MCP)`, tools `retain`, `recall`, `reflect` mapped | `Offline simulation — not Hindsight` |
| Analysis | `Groq (openai/gpt-oss-120b)` | `Offline deterministic heuristics — no LLM` |

Click **Check connections** before going on stage. In offline mode every memory badge is labeled
"(offline simulation)". Do not present offline results as Hindsight results.

## 2. Prepare history

Choose one:

- **Fast path (recommended for time-boxed demos):** `pwsh ./demo/seed-demo.ps1 -Reset`, or **System status → Seed demo data**.
  This creates INC-1042 (ADODB, verified fix, failed restart attempt) and INC-2041 (SQL replication with an engineer correction)
  and delivers their memory writes.
- **Live path (shows Confirm & Remember on stage):** seed only INC-2041 beforehand, then create INC-1042 live (step 3b below).

`-Reset` deletes only **local** SQLite data and the offline simulation file. It never deletes anything in a Hindsight bank.
In live mode, a re-seeded bank accumulates duplicate narratives across rehearsals; use a dedicated demo bank.

## 3. Walkthrough

a. **Memory OFF baseline:** Investigate → *Load a synthetic demo fixture* → `INC-1043` → untick *Use memory of past incidents* → **Analyze incident**.
   Generic assembly-load playbook; "Restart the service…" is among the steps.

b. *(Live path only)* Investigate → load `INC-1042` → **Analyze incident** → in the feedback form enter the fixture's feedback:
   - Outcome **Worked**, tick *I verified this outcome myself*.
   - Root cause: *The ADODB primary interop assembly was missing from the deployed bin folder…*
   - Resolution: *Corrected the dependency configuration (Copy Local=true, version pinned), rebuilt, redeployed…*
   - Attempted steps: *Restart the OrderService application pool / service* → **Failed**; *Enable Fusion log* → **Useful**.
   - **Confirm & Remember**. The badge moves Pending → **Remembered** after the outbox delivers (use **Sync now** to deliver immediately).

c. **Memory ON:** on the INC-1043 incident page click **Re-analyze (memory ON)**. Show:
   - Evidence panel: INC-1042 recalled, *why it matched* (same fingerprint `FileNotFoundException|ADODB|startup`) and *differences* (VM, application).
   - Step 1 is the verified INC-1042 resolution; the restart is flagged **Previously failed in INC-1042** and demoted.

d. **Side by side:** **Compare OFF vs ON** → Learning Lab metrics table (top hypothesis, cited incidents, failed fix as step 1, latency).

e. **Correction:** History → INC-2041 → feedback history shows v1 (network latency) **superseded** by v2 (publish option cleared by restore).
   Investigate a new replication 14013 failure with memory ON (paste the `INC-5201` probe from scenario S02 in
   `eval/scenarios.json`): guidance uses v2, and "Increase the replication agent QueryTimeout" appears as a failed attempt, not a fix.
   To show a correction live, use **Correct this feedback** on any incident's current feedback.

f. **Negative control:** load `INC-3041` (DNS) with memory ON → *No relevant memory yet*; ADODB is not cited.

g. **Insights:** **Reflect with memory**. Groups come from SQLite; the reflection text comes from the memory provider, and
   unknown incident references are replaced with `[unverified reference]`.

## 4. Reset afterwards

`pwsh ./demo/seed-demo.ps1 -Reset` (local data only).
