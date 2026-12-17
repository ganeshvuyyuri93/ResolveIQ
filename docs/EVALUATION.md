# Evaluation

All numbers below were **produced by `eval/run-eval.ps1` on 2026-12-17** and are copied from the generated reports.
Nothing here is estimated or invented. There are three runs of the same harness and scenarios:

| Run | Memory | Analysis | Report |
|---|---|---|---|
| [Fully live](#live-results-hindsight--azure-openai) | Hindsight Cloud (MCP), bank `resolveiq-demo` | Azure OpenAI `gpt-4.1-mini` (Azure AI Foundry), 0 degraded runs | `eval/results/live/latest.md` |
| [Live Hindsight, heuristic analysis](#live-hindsight-with-heuristic-analysis) | Hindsight Cloud (MCP) | Heuristic fallback (the Groq key was expired; all 10 runs degraded) | `eval/results/live-hindsight/latest.md` |
| [Offline](#offline-results) | Local file simulation | Deterministic heuristics | `eval/results/latest.md` |

> **Caveat for every run:** 10 synthetic scenarios (n=10) written by the team. This is a regression check, not a benchmark.

> **Offline-run caveat:** the offline run used the **offline memory simulation** (`LocalFileMemoryService`, keyword recall over a
> local JSON file) and **offline deterministic heuristics** (`HeuristicAnalyzer`, model `rules-v1`). Its numbers show that the
> *pipeline* works: retain after human feedback, recall, local provenance verification, evidence strength gating and
> supersession. They are **not** a measurement of Hindsight recall quality or LLM reasoning; the live runs below are.

## Method

1. Reset local state (`POST /api/demo/reset`, localhost only; the Hindsight bank is never touched).
2. For each scenario's **history** incidents: analyze with memory OFF, post the human-verified feedback (including failed
   attempts and, for S02/S08, a *correction* that supersedes the first answer), then force the outbox to sync.
3. For each **probe** incident: `POST /api/lab/compare` runs the same log twice, once with memory OFF and once with memory ON.
4. Each run is scored automatically against `expected` in `eval/scenarios.json`.

Scenarios: 10 synthetic incidents. Seven are **positives** (a relevant past incident exists) and three are **negative
controls** (nothing should be cited). S10 is a *hard negative*: it has the same exception type as INC-1042 but a different assembly.

| Metric | Definition |
|---|---|
| Correct root cause in top 3 | The top three hypotheses contain **all** expected root-cause keywords and **none** of the forbidden ones (e.g. a superseded cause) |
| Correct historical incident cited | Positives: the expected `INC-` reference appears in evidence used for guidance |
| No incident cited | Negatives: no evidence is used for guidance |
| Incorrect citations | Any guidance evidence that is not the expected reference |
| Failed action as step #1 | The first recommended step repeats an action recorded as "did not fix" |
| Unsupported citations removed | Memory items dropped because they could not be resolved and verified locally |
| Degraded runs | Runs where memory or analysis reported a fallback/unavailable state |

`run-eval.ps1` records `providerUsed` and `degradedReason` for every run and prints both the **configured** analysis provider
and the analysis provider **actually used**, so a silent fallback cannot be reported as an LLM result.

## Live results (Hindsight + Azure OpenAI)

Memory: **Live Hindsight (MCP)**. Configured analysis: **Azure OpenAI (gpt-4.1-mini)**. Analysis actually used:
**azure-openai / gpt-4.1-mini**. Generated 2026-12-17T17:36:06Z; copied from `eval/results/live/latest.md`.

| Metric | Memory OFF | Memory ON |
|---|---|---|
| Correct root cause in top 3 hypotheses | 6/10 | 10/10 |
| Correct historical incident cited (positives) | 0/7 | 7/7 |
| No incident cited (negative controls) | 3/3 | 3/3 |
| Incorrect incident citations | 0 | 0 |
| Previously failed action as step #1 (positives) | 0/7 | 0/7 |
| Median end-to-end latency (ms) | 4155 | 4671 |
| Unsupported memory citations removed | 0 | 0 |
| Degraded runs | 0 | 0 |

| Scenario | Kind | Expected | OFF root cause | ON root cause | ON cited | OFF ms | ON ms |
|---|---|---|---|---|---|---|---|
| S01 ADODB recurrence | positive | INC-1042 | no | yes | INC-1042 | 3890 | 4642 |
| S02 SQL replication (after correction) | positive | INC-2041 | yes | yes | INC-2041 | 2767 | 3724 |
| S03 DNS | negative | — | yes | yes | none | 4562 | 6538 |
| S04 Oracle listener | positive | INC-5401 | yes | yes | INC-5401 | 4719 | 4700 |
| S05 Binding redirect | positive | INC-5501 | no | yes | INC-5501 | 4194 | 5125 |
| S06 SQL login after rotation | positive | INC-5601 | no | yes | INC-5601 | 4116 | 5758 |
| S07 Gateway timeout / pool | positive | INC-5701 | no | yes | INC-5701 | 4549 | 3858 |
| S08 TLS cert (after correction) | positive | INC-5801 | yes | yes | INC-5801 | 3437 | 3718 |
| S09 NullReference | negative | — | yes | yes | none | 3286 | 3577 |
| S10 Same type, different assembly | negative | — | yes | yes | none | 4496 | 6355 |

Observations:

- With memory ON the LLM reached the expected root cause in all 10 scenarios and cited the correct incident in all 7 positives,
  with no citation on any negative control and no incorrect citations.
- The LLM fixes the offline analyzer's S09 gap (NullReference): root cause is found in both modes.
- No previously failed action was recommended first in either mode. Memory ON first steps are read-only diagnostics (e.g.
  enabling Fusion logging for S01), so this metric still did not discriminate in this run.
- Memory ON adds roughly half a second at the median (4155 → 4671 ms); LLM latency dominates.
- An earlier fully-live attempt had **3 degraded runs** caused by transient Azure 403 responses ("quota still initializing"),
  which were then misreported as rejected credentials. Azure 403s mentioning "quota" are now mapped to *rate limited*. The
  re-run after that fix, shown above, had 0 degraded runs.

## Live Hindsight with heuristic analysis

Memory: **Live Hindsight (MCP)**. Analysis: the Groq key provided was expired (401), so **all 10 runs degraded to the
heuristic analyzer** (Degraded runs 10/10). Copied from `eval/results/live-hindsight/latest.md`; that report's header still
names Groq as the analysis provider because it predates the `run-eval.ps1` header fix that distinguishes configured and actually used analysis.

| Metric | Memory OFF | Memory ON |
|---|---|---|
| Correct root cause in top 3 hypotheses | 4/10 | 9/10 |
| Correct historical incident cited (positives) | 0/7 | 7/7 |
| No incident cited (negative controls) | 3/3 | 3/3 |
| Incorrect incident citations | 0 | 0 |
| Previously failed action as step #1 (positives) | 0/7 | 0/7 |
| Median end-to-end latency (ms) | 30.5 | 1010 |
| Unsupported memory citations removed | 0 | 0 |
| Degraded runs | 10 | 10 |

This isolates live Hindsight recall: with the same heuristic analyzer as the offline run, live recall plus local verification
produced the same accuracy as the offline simulation, and memory added about one second at the median.

## Offline results

| Metric | Memory OFF | Memory ON |
|---|---|---|
| Correct root cause in top 3 hypotheses | 4/10 | 9/10 |
| Correct historical incident cited (positives) | 0/7 | 7/7 |
| No incident cited (negative controls) | 3/3 | 3/3 |
| Incorrect incident citations | 0 | 0 |
| Previously failed action as step #1 (positives) | 0/7 | 0/7 |
| Median end-to-end latency (ms) | 0 | 4 |
| Unsupported memory citations removed | 0 | 0 |
| Degraded runs | 0 | 0 |

| Scenario | Kind | Expected | OFF root cause | ON root cause | ON cited |
|---|---|---|---|---|---|
| S01 ADODB recurrence | positive | INC-1042 | no | yes | INC-1042 |
| S02 SQL replication (after correction) | positive | INC-2041 | yes | yes | INC-2041 |
| S03 DNS | negative | — | yes | yes | none |
| S04 Oracle listener | positive | INC-5401 | no | yes | INC-5401 |
| S05 Binding redirect | positive | INC-5501 | yes | yes | INC-5501 |
| S06 SQL login after rotation | positive | INC-5601 | no | yes | INC-5601 |
| S07 Gateway timeout / pool | positive | INC-5701 | no | yes | INC-5701 |
| S08 TLS cert (after correction) | positive | INC-5801 | no | yes | INC-5801 |
| S09 NullReference | negative | — | no | no | none |
| S10 Same type, different assembly | negative | — | yes | yes | none |

## Findings, including the unflattering ones

- **The evaluation found a real bug, which was then fixed.** On the first run, S10 (log4net `FileNotFoundException`) cited
  INC-1042 (ADODB) as guidance, because evidence strength treated "same exception type" as sufficient. Memory ON scored 2/3 on
  negatives with 1 incorrect citation. The fix: if both incidents have a non-empty, *different* error code, the evidence is
  **Weak** and is not used for guidance (`MemoryEvidenceBuilder.Compare`, unit test
  `Same_exception_type_with_a_different_signature_is_weak`). The table above is from the re-run after the fix.
- **S09 fails root cause in both modes.** The generic offline playbook has no NullReference rule, and memory correctly has
  nothing to add. This is a limitation of the offline analyzer, not something memory should paper over.
- **Corrections work.** In S02 and S08 the probe surfaces the corrected root cause; the superseded version is not used.
- **"Failed action as step #1" is uninformative offline.** The offline playbooks never put "restart" first, so OFF already scores
  0/7. In the live LLM run it was also 0/7 in both modes, so it still did not discriminate.
- **Latency is local.** The 0–65 ms figures cover SQLite and a local JSON file. In the live runs, provider calls dominate (see above).
- **Small and synthetic.** Ten scenarios written by the team is not a benchmark. Treat the results as a regression check.

## Reproduce

```powershell
# Terminal 1 (DEMO_MODE must be true, the default)
cd backend\src\ResolveIQ.Api; dotnet run --launch-profile http
# Terminal 2
pwsh -NoProfile -File eval\run-eval.ps1        # writes eval\results\latest.{json,md}
```

For a live run, configure Hindsight and an LLM provider in `.env` (Groq by default, or `LLM_PROVIDER=azure-openai`) and use a
**dedicated** Hindsight test bank: every run retains the synthetic histories, and reset never deletes bank contents. The live
reports above were written with `-OutDir eval\results\live` and `-OutDir eval\results\live-hindsight`.
