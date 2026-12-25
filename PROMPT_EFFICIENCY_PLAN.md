# Prompt efficiency analysis plan

The decision to support is how to spend the least quota to finish a given task at the required quality. The study will rank prompt types by the cost of completing comparable work and identify choices the user can make before sending a prompt.

## Starting evidence

The Windows widget syncs the hub's per-prompt ledger into `%LOCALAPPDATA%\UsageWidget\prompt_history.jsonl`. The December 3, 2026 inspection found 1,199 entries. Of these, 1,171 were marked done and 28 active. “Done” is a run status. Whether the user's goal was met requires separate evidence.

| Source recorded by the ledger | Prompts | Prompts with at least one measured model entry | Prompts using dispatch |
|---|---:|---:|---:|
| Claude | 836 | 48 | 0 |
| Antigravity | 274 | 24 | 2 |
| Codex | 84 | 67 | 10 |
| Dispatch | 5 | 0 | 5 |

The Android analytics client requests up to 250 ranked prompts by default. Selecting this view alone would bias the sample. Use the full ledger as the denominator and the ranked view for cross-checking definitions. The ledger provides titles, conversation and turn identifiers, model and thinking settings, token counts, timestamps and per-model quota attribution. Verify their contents by source before using them.

## Analysis sequence

1. **Establish coverage.** Freeze a dated snapshot and check its sync metadata. Deduplicate by prompt ID, keep active runs out of outcome rankings and reconcile counts with the hub where available. Audit quota method, token accounting, model, thinking level, title completeness, timestamps and conversation linkage by source and date. Keep unknown and rounded-zero readings distinguishable where possible. Flag resets, overlapping runs and mixed attribution. Keep five-hour and longer-window quota in separate columns for each provider pool.
2. **Identify what was requested.** Read a spread of titles across sources and projects before inspecting scores. Derive task categories from that sample, starting with explanation, planning, diagnosis, implementation and verification. Separately label how the request was phrased where the original wording is available, including named target, supplied evidence, acceptance condition and multiple requested outcomes. Mark ambiguous or truncated wording unknown. Tag a later turn as a clarification, correction, retry or new request. A planned second phase is new work.
3. **Reconstruct the cost of finishing.** Link turns and worker records pursuing the same goal using conversation, chronology, task identifiers and text. Count each cost once. Record evidence of completion, failure, rework or unknown outcome. Include failed attempts in cost and report unresolved goals alongside completed ones. For each comparable group, show median quota percentage points per completed goal, the middle 50% range, completion evidence and follow-up count. Also show total attributable quota across all attempts divided by confirmed completions where outcome coverage permits. Use elapsed time, cached and uncached input, output, thinking tokens and the widget's output-per-quota metric to explain differences. An extra worker or a longer answer alone earns no additional credit.
4. **Test decisions against comparable tasks.** Within provider pool, task type and approximate scope, compare model and thinking level, first turn versus related continuation, and a single bounded request versus a sequence of smaller requests. Match on project and period where feasible. Compare supplied prompt length only for original, complete text. Treat prior context size separately from the user's word count. For cache analysis, derive the idle gap from the previous turn's finish to the current turn's start in the same conversation when both are reliable. Examine cache-hit rate alongside absolute uncached input and quota. For dispatch, account for both coordinator and workers by pool and report elapsed time separately.
5. **Identify actionable ranges and check robustness.** Start with the observed distributions for prompt length, idle gap, turn index and prior context. Compare neighboring ranges with sufficient independent conversations. For model and thinking settings, compare the actual values observed on like tasks. Show counts, quota differences in percentage points and uncertainty by resampling conversations where feasible. Repeat using measured-only costs, then include estimates separately. Check whether results survive removing the largest project and the costliest runs. Report ties, reversals and comparisons with too little evidence. Reserve causal claims or precise thresholds for a controlled comparison if the records cannot distinguish the explanations.
6. **Write the advice guide.** Deliver a ranked table by task type and a decision table covering how to phrase the prompt, when to continue a chat, when to start fresh, and where model, reasoning effort or delegation changed the outcome. Prioritize recommendations by avoidable quota across the history as well as typical cost per occurrence. For each recurring mistake supported by comparable examples, show a short redacted example, a better version, the observed cost difference and the confidence in the recommendation. For unsettled questions, specify the smallest matched comparison that would resolve them.

## Implementation references

- Windows ledger and sync semantics in `windows/UsageWidget.Core/Data/PromptHistory.cs`.
- Ranked prompt fields and aggregate metrics in `app/src/main/kotlin/com/usagewidget/data/EfficiencyAnalyticsClient.kt`.
- Per-model attribution, worker detail, widget metrics and fallback ratios in `app/src/main/kotlin/com/usagewidget/data/DispatchPromptClient.kt`. Keep fallback estimates identifiable throughout the analysis.
