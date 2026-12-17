# Demo script (2–3 minutes)

Judge-facing talk track. The operator setup and exact clicks are in [demo/run-demo.md](../demo/run-demo.md).
All incidents are **synthetic**: no real company, customer or production data.

> **Mode honesty:** only call it "Hindsight" if System status shows `Hindsight Cloud (MCP)`. In offline rehearsal the
> UI says "Offline simulation — not Hindsight" and "Offline deterministic heuristics — no LLM"; say exactly that.

| Time | Screen | Say |
|---|---|---|
| 0:00 | System status | "ResolveIQ is an incident investigator that **learns from verified resolutions**. Memory is Hindsight Cloud over MCP; analysis is an LLM (Groq, or Azure OpenAI `gpt-4.1-mini` as in our verified live run; name whichever System status shows). Both are live: you can see the mapped tools: retain via `sync_retain`, `recall`, `reflect`." |
| 0:15 | Investigate, INC-1043, memory **OFF** | "This is a new ADODB startup failure. With memory off, the analysis is reasonable but generic: a standard assembly-load playbook, and *restart the service* is in there." |
| 0:40 | INC-1042, feedback form | "Last week an engineer resolved a similar incident. Restart did **not** fix it; the binding log was useful; the real fix was dependency configuration. They tick *I verified this myself* and click **Confirm & Remember**." Show the badge go to **Remembered**. "That is a real Hindsight `retain`, written through an outbox so it is never lost and never duplicated." |
| 1:05 | INC-1043, **Re-analyze (memory ON)** | "Now memory is on. ResolveIQ recalls INC-1042, and the evidence panel shows **why it matched** (same fingerprint) and **what differs** (different VM, different framework). The verified fix is step 1; the restart is flagged *Previously failed in INC-1042*." |
| 1:30 | **Compare OFF vs ON** | "Side by side: same log, different guidance. Every memory-backed claim links to a real, locally verified incident. If Hindsight returns something we cannot verify, it is dropped, not shown." |
| 1:50 | History, INC-2041 | "Memory must be correctable. This engineer first blamed network latency, then corrected it to a missing publication option. v1 is marked **superseded**. A new replication failure gets the corrected cause, and the old fix shows as *failed*, not as advice." |
| 2:15 | Investigate, INC-3041 (DNS), memory ON | "A negative control: an unrelated DNS failure. **No relevant memory**: we do not force a citation." |
| 2:30 | Insights, **Reflect with memory** | "Insights groups recurring signatures from our database, and Hindsight `reflect` synthesizes the pattern across them. Incident references it cannot verify are marked *unverified*." |
| 2:45 | Close | "Evaluation over 10 synthetic scenarios is in docs/EVALUATION.md, including the bug the evaluation caught." |

## Backup lines

- **If Hindsight is slow or down:** the evidence panel shows *Memory unavailable* and the analysis continues without it.
  "It degrades loudly, not silently."
- **If asked "is this hard-coded?":** the fixtures are logs and feedback only. No answer text is hard-coded in the analysis
  path; turn memory off and the citations disappear.
- **If asked about the numbers:** quote the fully live run in EVALUATION.md (Hindsight + Azure OpenAI `gpt-4.1-mini`, 0 degraded:
  root cause top-3 6/10 → 10/10, correct citation 7/7, no citation on 3/3 negatives). Say it is 10 synthetic scenarios, not a
  benchmark. Do not quote the offline run as live performance.
