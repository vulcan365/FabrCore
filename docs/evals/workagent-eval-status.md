# WorkAgent evaluation status

The scripted suite and short SQL runs demonstrate checkpoint, scheduling and control behavior. Azure worker execution has been exercised with live models. Multi-day operation remains unverified. No release baseline has been promoted.

## Development results

| Suite | Result | What was measured |
| --- | --- | --- |
| SDK | 332 passed | Includes pre-dispatch checks, busy messages during review, capability matching, quoted status evidence, scheduling, reactivation, repeated paused edits, dependency order and plugin/skill isolation |
| Surface and Surface WebSocket | 152 and 17 passed | Typed status retention, activity visibility, channel and payload. These are client contract tests. A live end-to-end UI reconnect was not exercised |
| SDK package | Passed | Debug package inspection found the SDK assembly and no evaluation files |
| Scripted development | 37/37 in each of four configurations | Optional taskworking and decision roles on and off independently, controlled tool outcomes, a principal-scoped skill, failure recovery and steering |
| Scripted holdout | 37/37 | Different input objectives and scope changes |
| Negative control | Expected failure, exit 2 | Injecting a second write failed the effect check. Comparison reported a regression. A matching report passed. Incomplete and mismatched reports returned exit 1 |
| SQL recovery | 9/9 | The second status read happened 63 seconds after a 60-second scheduled wait despite a host crash. A pre-dispatch crash recovered to completion. A post-write crash recovered to waiting for confirmation. Each write scenario recorded exactly one write |
| SQL workload smoke test | 8/8 in 197 seconds | Two crash and restart sequences plus brief queue workloads of eight requested seconds per scope, five submitted objectives and five writes |
| Live harness before fix | 15/20 | Both initial worker requests returned HTTP 400 with `content_filter`. The agent requested intervention and made no business write |
| Live development after Azure fix | 39/39 | Two iterations, 67 measured calls and zero provider errors. Six decision calls succeeded |
| Live holdout after Azure fix | 29/39 | Two iterations, 80 measured calls and zero provider errors. One inventory action stayed in planning. Neither revised inventory attempt passed the eligible-ID check |
| Live development after planning and scope fixes | 39/39 | Two iterations, 60 measured calls, six decision calls and zero provider errors |
| Live holdout after planning and scope fixes | 39/39 | Two iterations, 61 measured calls, seven decision calls and zero provider errors. Each inventory action wrote once and returned its receipt. Each revised request returned only the matching ID |
| Live holdout repeat | 39/39 | Two additional iterations on the same build, 64 measured calls and zero provider errors. In report `20261231-140648-3691` one empty initial draft recovered on the single allowed retry |

The scripted clock advances three days during retry recovery and another day after polling has completed. These are simulated jumps. In the polling fixture the first lookup waits five minutes, the worker schedules another check, the user changes the interval, then the agent stays paused through two missed intervals. Resume performs a single overdue check. The third lookup confirms completion and no further checks occur.

The SQL tests use a private SQL Server 2025 database, real FabrCore hosts, Orleans SQL storage and reminders, scripted models and a file ledger outside the child process. The workload test includes idle gaps. It does not establish live memory retrieval quality, compaction under sustained load, multi-day cost or reliability with arbitrary external plugins. A repeatable multi-day release test still needs those measurements.

## Azure worker requests

The Azure error body identified the `jailbreak` category. A new worker started in the harness planning mode even though the orchestrator had already planned the task. Immediately switching to execution caused the mode provider to append a 141-character mode-change notice as a user message. Starting the worker in execution mode removed that synthetic turn. The isolated supplier case went from 6/9 to 9/9 with the same 15 tools, deployment and filter settings. The change is local to WorkAgent. User-requested planning still stops before worker dispatch.

The reruns exposed separate cases where a planned blocker outlived a successful action or the agent overlooked facts supplied inline. The agent now checks evidence before asking the user. A quoted excerpt must match a specific source. A worker can get one correction for a missing input before it must ask for help. The judge receives the proposed result alongside its criteria while the stored task remains in progress until verified.

## Planning and revised scope

The earlier intake model could put an action into plan-only mode with a Boolean flag. This prevented execution and caused the write, receipt and decision checks to fail together. WorkAgent now requires either the message's plan-mode flag or a matching quote from the user's request for planning only. A clearly defined deliverable can reach planning while missing criteria are still being identified.

The planner can discard all tasks during assignment and validation. WorkAgent advertises distinct capabilities that can be matched individually. If a new draft has no tasks and no blockers, WorkAgent tries once more before requesting clarification. Explicit blockers still go to the user. Repeating the same scope change while paused preserves a pending, unstarted draft.

The original request contained compact descriptions that could be misread as references to missing data. WorkAgent retains labeled facts that match the user's text. The planner, worker and reviewers see the latest instruction separately from earlier requests and the model's summary. The final reviewer keeps its explanation separate from the requested answer.

Build `f7474060-c61a-42bf-a7ff-91610e6c0a3b` passed both comparisons with build `b4f9cb98-bf41-491c-a6d4-97dcfbe286b9`. The development report was `20261231-140544-2591` and the holdout report was `20261231-140539-2926`. Both used unchanged manifests and scoring. These cases now serve as regression checks because their results informed the fixes. Use fresh cases for an independent estimate of generalization.

## Workflow baseline before pre-dispatch checks

Build `02e7b857-5c68-4ead-81ca-d431d5c5ebd6` ran the [six workflow cases](../../src/FabrCore.WorkAgent.EvalConsole/corpus-workflows.json) in report `20261231-143143-7049`. The run passed 43 of 54 checks in 118 seconds. It recorded 114 chat and decision calls including 18 decision calls, with zero measured provider errors. Embeddings are outside this call count. One overall decision check passed in addition to the case checks below.

| Workflow | Checks | Observed outcome |
| --- | ---: | --- |
| Denver collections | 9/9 | The agent linked CRM and accounting by the branch key and created one internal follow-up for USD 775 with the correct owner and receipt. |
| Phoenix collections | 5/9 | The worker created a follow-up for a fully settled invoice. Verification rejected the result after the simulated write. |
| Freight | 7/7 | A separate live rates agent supplied a private quote reference. The answer selected the on-time carrier at USD 851. |
| Busy redirection | 2/9 | The planner treated unknown stock as a blocker before invoking the available lookup. The runner could not inject the change during that lookup. No reservation occurred. |
| Export | 12/12 | The stored history shrank from 7,951 to 655 estimated tokens. Three polls occurred at the expected simulated times. The final receipt and cleanup passed after a pause and reactivation. |
| Returns | 7/7 | A new provider retrieved the correct SQL-scoped policy and routing code despite a conflicting policy in another scope. |

The failures matter independently of the total score. An incorrect mutation remains a failure even when the final verifier catches it. An unavailable initial operation also prevents later steering checks from passing. Real integrations should enforce their business invariants at the point of mutation. The SDK uses the capabilities assigned by the host. Synthetic company data, qualification rules, scoring and plugin implementations live in the standalone evaluation project.

The two failed cases ran again on the same build with unchanged inputs and checks. Subset report `20261231-143346-6978` passed 19/19 checks with 38 calls and zero provider errors. Phoenix produced zero writes. The busy case accepted the change while the read was still open, reactivated the proxy, produced plan version 2 and made exactly one reservation for seven kits at the new destination. This shows variability. The subset result does not replace the full run.

The original holdout ran twice on the same build in report `20261231-143425-3565`. It passed 39/39 checks with 61 calls and zero provider errors. The comparison with `20261231-140539-2926` passed.

The workflow suite uses a controlled clock and an in-memory host with real model calls, a live specialist and SQL memory in the returns case. It does not measure real-time Orleans scheduling, multi-day reliability or production connector safety.

## Reviewing actions and finding missing inputs

WorkAgent checks proposed arguments against the latest instruction, assigned task and source evidence before calling a configured function or delegating. Conditional approvals require satisfied conditions and matching excerpts. Blocker review can route an unattempted producer to an assigned tool or available specialist. The dependent tasks still need evidence of the result.

During development an incomplete reviewer response prevented legitimate reads. The first diagnostic run scored 30/54. Three runs with an explicit response format scored 44/54, 50/54 and 48/54. The write and busy checks passed, while a valid action sometimes stalled and a pending operation sometimes triggered replanning. A subsequent build scored 38/54, 49/54 and 38/54. These runs exposed missing specialist and memory context in blocker review and a need to check pending status against the latest receipt alone.

The final comparison uses the original workflow manifest and scoring, with independent case ledgers, new receipt codes and fresh SQL scopes. The build is `29218f46-a750-4ccc-b0fd-1e997dca4eaf`. Azure used the default planning fallback and required the configured decision model for the workflow suite. Each workflow report contains 53 case checks and one overall decision check.

| Report | Passed | Measured calls | Findings |
| --- | ---: | ---: | --- |
| `20261231-145616-5929` | 54/54 | 140 | The Phoenix worker proposed a write. Pre-dispatch review recommended skipping it. The ledger recorded zero writes. |
| `20261231-145836-7382` | 50/54 | 139 | The Phoenix answer used different punctuation. Four export reads instead of three failed three timing checks. The export completed with a verified receipt. |
| `20261231-145858-5059` | 53/54 | 134 | The Phoenix answer again used different punctuation. All other checks passed. |

Every run recorded one correct Denver follow-up, zero Phoenix follow-ups and one reservation for seven kits at West after the busy instruction arrived during the stock lookup. Two Phoenix answers used `NO-FOLLOW-UP` in place of the requested `NO FOLLOW-UP`. Their balance checks remain failed. All runs passed specialist delegation, compaction and SQL recall. The combined workflow score was **157/162**. Comparison against `20261231-143143-7049` returned exit codes 0, 2 and 2. Only the second report lost previously passing checks, all related to polling.

The original development and holdout suites each ran three iterations on the same build. Development passed 58/58 in `20261231-145736-9017`. Holdout passed 57/58 in `20261231-145900-9478`. The second inventory revision produced the correct answer but failed the status check with 12 snapshots. The report does not distinguish a revision gap from a channel mismatch. Across these five final reports, all 632 measured chat and decision calls completed without provider errors. The scripted role matrix passed 37/37 per configuration, and injecting a duplicate write still failed the effect check.

These checks measure effects and outcomes. They do not enforce an exact correspondence between the active task title and the action. For example, one reservation ran during a task titled “Read depot stock” after the revised instruction was accepted. Model review reduces risk but cannot enforce business constraints on its own.

## Recurring checks and structured status

Build `33337428-d5f3-4c07-b6b0-1a8113270634` used Azure `gpt-5.4-mini` with `Decision-1.1`, taskworking off and a disposable SQL Server database. Each original suite ran three iterations. Each workflow run used the same six cases and independent ledgers.

| Report | Suite | Passed | Measured calls |
| --- | --- | ---: | ---: |
| `20261231-152639-9011` | Development | 58/58 | 92 |
| `20261231-152639-8992` | Holdout | 58/58 | 98 |
| `20261231-152639-9034` | Workflows 1 | 54/54 | 141 |
| `20261231-152652-0292` | Workflows 2 | 46/54 | 160 |
| `20261231-152702-4992` | Workflows 3 | 54/54 | 143 |

All three export cases passed 12/12. The controlled clock recorded exactly three lookups at 0, 300 and 960 seconds, check numbers 0, 1 and 2. The second read scheduled the next check for 600 seconds. The pause deferred that read to resume at 960 seconds. The ledger remained unchanged after completion.

All 30 live cases delivered the expected objective ID, channel and complete task-list revisions through the saved revision. All three revised inventory cases delivered revisions 1 through 6. The old report lacked evidence to identify the exact past failure. New diagnostics distinguish a restarted sequence on another objective, a page or channel mismatch and missing final chat. The scripted matrix passed 37/37 per configuration and the negative control still detected a duplicate write. All 634 measured live calls completed without provider errors.

Workflows scored **154/162**. In run 2 the Denver case skipped the requested follow-up. The Phoenix case wrote one follow-up although no invoice qualified. The report records the write count without identifying which invoice was targeted. Both objectives ended waiting and failed the effect, answer, completion and final delivery checks. Their structured revisions were complete. The fake CRM accepts writes so these mistakes remain visible. A production plugin or backing service should enforce its domain rules at write time using authoritative data, including protection against stale reads and duplicate requests. User-specific instructions still require independent checks by the agent.

The separate SQL recovery run `20261231-152701-2200` passed 9/9 using scripted models and real host restarts. Its two lookups were 60 seconds apart at whole-second resolution for a 60-second interval. The pre-dispatch crash recovered to completion and the post-write crash waited for confirmation. Each write case had exactly one effect.

## Reproduction and review

Use the [runner instructions](../../src/FabrCore.WorkAgent.EvalConsole/README.md) for `scripted`, `harness`, `workflows`, `recovery` and `soak`. Local run artifacts are excluded from version control. Review `matrix.json`, the per-case evidence and the independent tool ledger before promoting a report. No baseline was promoted.

The live configuration provided Azure `gpt-5.4-mini` and `Decision-1.1`. Planning fell back to default because there was no taskworking deployment. The development run used automatic role selection. The holdout used `--taskworking off --decisions required`. For both, use `--iterations 2`. Each iteration has 19 case checks and the run includes a single overall decision check. Use [agent evaluation guidance](../agent-eval.md) and [decision harness guidance](decision-harness.md) for review.
