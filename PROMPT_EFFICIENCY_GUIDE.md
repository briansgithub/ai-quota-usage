# How to get more finished work from your AI quota

**Start with one outcome, name the target, and tell the agent what evidence will let it stop.** Use a fresh chat for independent work. Continue in the same chat when the next decision depends on what the agent just learned. Start routine work at medium reasoning effort and reserve higher effort for a specific unresolved question. These are working defaults from your history. The data is strongest on rework and weakest on which model delivers equal quality most cheaply.

## Where your quota went

I inspected 1,199 prompt records in the December 3, 2026 Windows widget snapshot. After removing active runs, analyzing dispatch separately, restricting comparisons to the source's own quota pool, and collapsing duplicate turns, the direct-chat analysis contains **1,027 turns** across Claude (687), Antigravity/Gemini (266), and Codex (74). In those three groups the most expensive tenth of turns accounts for **44%, 40%, and 59%** of attributed five-hour usage respectively. Even after removing turns with a recorded cutoff, the shares are **41%, 41%, and 46%**. Preventing one unnecessary investigation has more potential than shortening a string of ordinary questions.

A **point** below means one percentage point of that provider's five-hour quota. The widget derives per-prompt weekly or monthly usage from five-hour usage and a pool ratio. The five-hour reading is the more informative comparison here. Token counts, quota points, elapsed time, and task success answer different questions.

## Which prompts tended to cost least and most?

Here are the Codex categories with at least five measured direct turns, ordered by median. Reading the last column alongside the middle one matters. Codex can assign sub-one-point changes an estimate, which removes many of the cheapest turns from the measured subset.

| Prompt purpose | Median measured points | Middle half | Measured turns | Median including estimates |
|---|---:|---:|---:|---:|
| Supply a fact, correction, or handoff | 1.5 | 1–2 | 6 | 1.0 |
| Diagnose a fault | 3 | 2–6 | 9 | 3.0 |
| Ask for an explanation, advice, or draft | 3.5 | 1–6 | 8 | 1.5 |
| Run a known operation, build, or deploy | 4 | 1–5 | 5 | 4.0 |
| Implement a change or approved plan | 11 | 6–17 | 9 | 8.5 |

**Implementation was the highest-cost category with adequate coverage.** The order of diagnosis and explanation changes when estimates are included. Removing recorded cutoffs lowers the implementation median from 11 to 6 points, while explanation stays at 3.5. The measured implementation-minus-explanation gap was 7.5 points. It stayed positive when removing either of the two largest workspaces separately, and fell to 2.5 points when removing the costliest 5% of measured turns. A conversation-level bootstrap interval was 0–16 points. Budget extra room for implementation, especially when a run might hit a limit. Treat the exact multiplier as uncertain.

Other providers give useful checks. In a random sample of estimated Claude turns, known operations and explanations both cost about **1.4 points**, diagnosis **2.42**, implementation **3.29**, and approvals or resumptions **6.15** (10, 15, 6, 17, and 13 turns). Four measured Claude resumptions had a median of **0.62**, so an approval has no dependable price by itself. It inherits the work it authorizes. In one Gemini conversation, five measured explanation/advice turns had a median of **1.01** against **3.75** for twelve implementation turns. Planning and verification had too few independent measured cases for a reliable position. A costly feature can still be an efficient purchase when it delivers the feature on the first attempt.

### What a finished task actually cost

These examples follow an identifiable goal through the relevant turns of an Antigravity chat. They show why the turn ranking alone can mislead.

| Goal and evidence of delivery | Turns | Five-hour points attributed |
|---|---:|---:|
| Update the usage widget over wireless ADB. The reply identified the installed build and device. | 1 | 0.41 estimated |
| Produce four clock icon concepts, then three variations of the selected concept. Both sets appeared in the reported deliverables. | 2 | 1.91 estimated |
| Add the second frozen totals row. The reply reported implementation and installation. | 1 | 1.00 measured |
| Refresh the clock-face design, reverse two unwanted visual changes, and install the remainder you asked to keep. The second reply reported restoration, passing tests, and installation. | 2 | 8.18 estimated |
| Complete the requested native-Windows Discord test after bot, device, and environment changes. The last reply reported the expected exchange with WSL shut down. | 5 | 23.06 estimated |

The icon follow-up refined an idea after the user saw it. The clock-face follow-up reversed part of the first implementation. Counting each as “one extra prompt” would hide that distinction.

## What to change in your prompts

### 1. Specify the visible result and how to test it

On the quota widget, the first optimization turn reported a successful build and install. You then reported that tapping the toggle still produced no noticeable improvement. The next turn returned device-side toggle timings. Those last two turns used **1.0 and 2.0 measured points**. The earlier debugging turn used another **5.69 estimated points** and also added settings, so assigning all of it to the slow toggle would overstate the cost.

**Suggested wording:** “On the Pixel 9 Pro home-screen widget, fix the delay between tapping Long/5h and seeing the table values switch. Measure the current behavior, make the smallest effective change, install it, and verify both directions on the device. Report what you timed and any delay the measurement misses.”

Caching was a reasonable hypothesis. Lead with the failing behavior and its test, then offer caching as a possible explanation. That gives the agent room to diagnose a different bottleneck.

### 2. Put target, environment, and finish condition together

One Discord test moved through the wrong bot, a blocked message delivery, a device switch, and a final native-Windows rerun. Five related turns used **23.06 estimated Gemini points**. The last turn alone cost **4.87** and produced the agent's report of a successful run with WSL shut down. You had already specified native Windows earlier. The agent lost that constraint during execution. The device switch was also a later decision. Neither the whole chain nor the final 4.87 points is a proven saving.

**Suggested wording:** “Test the intended Discord bot end to end from the Pixel 9 Pro with WSL shut down. Confirm the bot identity and the running environment before sending the test. Finish when the phone receives the expected reply.” For an ordinary install, your shorter request naming the widget, the Pixel, and wireless ADB already worked well. The transcript reported the installed build in one turn for **0.41 estimated points**.

### 3. Name anything a redesign must preserve

The clock-face redesign requested a modern look while retaining its features. After seeing it, you specified that the sleep-stage plot and predicted-energy colors should be preserved. The first turn cost **5.66 estimated points**. The next cost **2.52** and included the reversal, commit, and device install. It is impossible to isolate the reversal's cost. Later contrast changes were legitimate design iteration.

**Suggested wording:** “Modernize the clock face. Preserve the sleep-stage curve and predicted-energy colors. Show one preview before changing the app.” Use a preview when you need to discover your preference. Name known constraints up front.

### 4. Limit the investigation before trimming your word count

I matched 166 complete, plain-text Antigravity requests to their local transcripts. Median attributed cost was **1.23 points for 15 words or fewer**, **1.06 for 16–50**, and **2.22 for 51+** (53, 78, and 35 turns). The middle group was cheapest. There is no defensible word limit here. Prompts naming a device or platform also had a higher median cost, but many requested installation or testing. Omitting the target would be a poor inference.

The clearer signal was how much work followed. Among estimated turns in that transcript subset:

| Model responses within one user turn | Turns | Median five-hour points | Median elapsed time |
|---|---:|---:|---:|
| 1–3 | 64 | 0.52 | 10 seconds |
| 4–9 | 40 | 1.29 | 1 min 38 sec |
| 10–24 | 25 | 2.34 | 5 min 49 sec |
| 25+ | 19 | 8.29 | 12 min 43 sec |

In all eight conversations containing both 1–3-response and 10+-response requests, the longer runs had higher median cost. The estimates themselves use token volume, so part of this relationship is built in. Use this as a way to budget scope. All 19 of the 25+-response cases had estimated costs.

**Suggested wording for a diagnosis:** “Start with the failing log and the code path that produced it. If they establish the cause, show the evidence and stop. Expand the search only if those disagree.” For an independent extra feature, a separate request makes its budget visible. Bundle steps like fix, test, and install when all three define the same outcome.

## Fresh chat or continuation?

**Keep a related investigation in the same chat. Start fresh when the next task can be described with a few facts and a file, log, or commit reference.** Starting fresh for every prompt would discard useful context and did not eliminate cache use in this history.

| Provider | Turns, first / later | Median cache hit, first / later | Median uncached input tokens, first / later | Median five-hour points, first / later |
|---|---:|---:|---:|---:|
| Claude | 104 / 583 | 94.9% / 99.2% | 55,180 / 29,099 | 1.22 / 2.24 |
| Codex | 17 / 57 | 88.0% / 98.0% | 28,254 / 12,658 | 1.0 / 4.0 |

These are whole-turn totals, including repeated model calls inside the first prompt. Later turns typically read fewer fresh tokens yet used more quota. Task difficulty, additional calls, and the volume of cached context can all contribute. A high cache-hit percentage is a poor reason by itself to keep an unrelated task in a long thread. For a restart, carry over the **goal, current state, decisive evidence, and next test**. There were only seven usable Claude gaps of 30 minutes or more and five for Codex. The history gives no reliable cache-expiration time or optimal restart minute.

## Do model and reasoning settings matter?

| Decision | What your history shows | Working default |
|---|---|---|
| Codex model | At high effort, GPT-6.2 Sol used a median **2 measured points** (24 turns, 8 conversations), versus **8** for Astra (13 turns, 6 conversations). Sol had 19 of 24 turns in Cleanup. Astra had 9 of 13 in Projects. Within Cleanup explanation requests, the medians were 1 and 5.5, from only 3 and 2 turns. | Try Sol for routine inspection, explanation, or a bounded edit. Escalate when a concrete issue remains or extra reasoning is worth the quota. An across-the-board fourfold saving cannot be inferred. |
| Claude effort | On Opus 5, estimated medians were **1.46 medium**, **2.63 high**, and **3.21 xhigh** (46, 165, 156 turns). In the music-catalog workspace the order reversed between high and xhigh, **3.58 versus 2.52**. | Use medium as a starting point for well-specified tasks. Use high for difficult diagnosis or design. The history gives no reason to leave xhigh on for everything. |
| Gemini effort | Across direct Neon turns with explicit settings, the typical costs were **0.76 low**, **0.83 medium**, and **1.90 high** (26, 34, 147 turns, mostly estimates). Within four conversations with at least three high and three medium estimated turns, the high median exceeded medium in all four. One comparison was nearly tied, **2.85 versus 2.80**. | Try low or medium for narrow requests. Higher settings were often selected for harder work. Equal-quality savings still need a matched test. |
| Dispatch | Only **17** raw prompt records used dispatch, including 5 standalone records. Eight Codex-hosted runs reported parallel speedup, with a median **1.20×** and middle half **0.66–1.85×**. Three Codex-hosted runs also charged Gemini. | Use it for independently testable pieces or to use a different available quota pool. Count coordinator and worker usage by pool. The sample does not establish a quota saving for routine one-shot tasks. |

A practical comparison for a setting you use frequently is to replay a small set of representative tasks from identical saved starting states. Hold the prompt and acceptance test fixed, alternate which setting goes first, and include retries. Compare points per passing task, elapsed time, and failure count. A lower setting earns a place as the default when it repeatedly passes at lower total cost.

## How outcomes and uncertainty were handled

- **Source.** The Windows widget's full local ledger covered August 9 through December 3, with uneven capture across months and providers. All 1,199 prompt IDs also appeared in the dispatch repo's newer ledger. The study kept the frozen widget snapshot. The snapshot's SHA-256 starts with `666dfaf6d547fa96`. The central ranked view defaults to 250 rows. The snapshot included 28 active runs and 17 dispatch rows. Six additional direct Antigravity turns charged a Claude pool. Among the remaining direct Claude rows, I collapsed 121 repeated source/timestamp/title entries, keeping the lowest prompt ID. Of those, 113 also repeated all four token counts. Eight differed and their attribution remains uncertain.
- **Prompt typing.** I reviewed 271 distinct eligible turns across the three sources, assigned a primary purpose to 229 and left 42 ambiguous. The design included the eligible measured rows and Codex estimates, with seeded samples of Claude and Gemini estimates. This oversamples measured turns. Measured and estimated samples are reported apart where sampling affects the ranking. The ledger caps titles at 120 characters, a length reached by 617 raw records. Word-count and response-count analysis used locally matched original Antigravity text, excluding wrappers, quoted logs, and blank approval messages. The “also / in addition / as well as” group cost 3.61 median points (18 turns) versus 1.09 (148), a signal of additional scope rather than an effect of those words.
- **Attribution.** Of the 1,027 direct turns, 106 had measured entries and 921 were estimated. The source can allocate a shared meter change by token weight. Codex can also use the change since an earlier reading in a quota window, which may include concurrent activity. A measured point is still an attribution. The existing telemetry proxy charges uncached input, 0.15 times cached input, and 4 times output plus thinking tokens. Those are estimator weights. Antigravity's cached count exceeded its input field on 243 raw rows, so the Claude/Codex cache-rate calculation was restricted to those two sources.
- **Completion.** The ledger has a run-status field and lacks a user-acceptance field. Even the eligible “done” rows include 27 quota cutoffs. Category-wide rankings therefore report cost per turn. The case studies reconstruct related turns and inspect the next request and the assistant's reported test, install, or render. They can establish rework or reported delivery. They cannot establish how much an untried rewrite would have saved or provide a defensible history-wide quota-per-success rate.
- **Implementation references.** The widget's `PromptHistory.cs`, `EfficiencyAnalyticsClient.kt`, and `DispatchPromptClient.kt` define the data surface. The companion dispatch repo's `analytics.py`, `prompt_telemetry.py`, and `store.py` supply the title limit, cost attribution, and long-window conversion.
