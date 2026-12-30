# Decision 1.1, memory continuity and MAI-Thinking-1

Live Foundry runs, 2026-12-30 UTC. The [initial baseline](decision-live-results.md) predates these changes. Each pair below uses the revised implementation with Decision disabled and then required. The arrows show control → Decision, independent of execution order. Times and estimated USD are totals per arm. Some independent runs overlapped.

**Keep the current chat default.** Decision produced the largest savings on large memory selection. The graph extraction changes improved directed facts across both arms. Decision on its own did not consistently make ingestion or the summary step cheaper.

## GPT-5.4-mini

| Stage | Correct | Seconds | Time change | Estimated USD | Cost change |
| --- | ---: | ---: | ---: | ---: | ---: |
| 200-header exact selection | 33/36 → 36/36 | 36.23 → 30.33 | −16.3% | 0.32088 → 0.03975 | −87.6% |
| SQL recall | 13/14 → 14/14 | 12.16 → 7.83 | −35.6% | 0.01128 → 0.00543 | −51.9% |
| Graph ingestion, v3 directed facts | 12/18 → 15/18 | 61.65 → 75.78 | +22.9% | 0.09320 → 0.09811 | +5.3% |
| Combined graph and memory answers | 12/12 → 12/12 | 25.86 → 19.64 | −24.0% | 0.01189 → 0.00678 | −43.0% |
| Compaction alone | 4/4 → 4/4 | 26.06 → 26.91 | +3.3% | 0.02198 → 0.02223 | +1.1% |
| Recall after compaction | 28/28 → 28/28 | 24.50 → 16.06 | −34.5% | 0.02491 → 0.01371 | −45.0% |
| Compaction and recall together | 32/32 → 32/32 | 50.56 → 42.97 | −15.0% | 0.04690 → 0.03594 | −23.4% |

The last row sums the preceding two. Both workflows passed 72/72 including lifecycle checks. In the earlier run both passed 71/72. The SQL control missed one historical checkpoint. The combined harness used fixture candidates and live model calls. Both arms passed all evidence, scope, budget and answer gates.

### Large memory selection

All 200 headers were scored in four batches per question. Multiple plausible hits or uncertainty triggered chat comparison over just the surviving records. Invalid or incomplete batches retain full fallback. The candidate made 144 Decision calls and 26 chat calls, with 13,242 chat input tokens versus 466,632 for the control. Both completed without throttles or missing usage. The control included a 5.2-second pause between cases for quota management. Pauses are outside the timers. Costs at uncached rates fell 88.8%.

The earlier Decision arm selected 30/36 sets exactly and passed 29/36 strict gates. It repeated one order and encountered throttling and a timeout. This run uses three seed orders, two ID formats and six questions. Repeated questions limit generalization. Compare speed within this run.

### Graph quality

Three passes per side ingested the first 30,000 characters of each of RFC 8259, 4180 and 9562. Each started with 14 taxonomy rows. Both retrieved the right document first 9/9 times. Timing covers ingestion. Decision classified known taxonomy, while chat still generated all edges. The candidate saved three chat requests but generated 19,395 output tokens against 16,948. The measured cost increase was 3.9% at uncached rates.

The initial prompt-only trial degraded extraction. The retained approach highlights short supporting source statements and checks direction. Missing endpoint recovery requires a generated high-confidence edge and explicit source evidence. Negation and unrelated-edge guards were tightened after the three primary passes. The separate gzip holdout used those guards.

| Stored positive facts | Previous off | Previous Decision | Revised off | Revised Decision |
| --- | ---: | ---: | ---: | ---: |
| Original labels | 5/18 | 5/18 | 13/18 | 14/18 |
| Same v3 labels applied to both sets of saved graphs | 8/18 | 6/18 | 12/18 | 15/18 |

The original manifest treats publication as authorship. The v3 manifest distinguishes these roles and revises citation and alias matching. The trace command verified source hashes and scored stored edges separately from offline predictions. All arms passed the v3 forbidden-edge check on all three passes. The three revised Decision misses were the same ECMA-404 publisher edge. On the separate gzip document both arms retrieved the right source and matched DEFLATE while missing CRC32 (1/2). Six repeated positive labels measure coverage only. They do not establish general graph precision or a causal accuracy gain from taxonomy routing.

### Long-running agents

Only the [memory-aware lifecycle](../../src/FabrCore.Host/Memory/README.md#memory-aware-compaction) adds topic pointers. Ordinary SDK history is unchanged. The handover retains unresolved work, instructions and approval gates. A bounded, refreshed directory points to scoped records. Recent turns remain in the transcript. Copy a marker into the optional recall tool to read the current primary chunk without a model call.

The first two-compaction test passed 22/22 on both arms. The strengthened test put RED-11 in the first handover, replaced it with GREEN-72 in the second and added four checks for scoped reads and record changes. It scored **25/26 → 26/26**. The control found the owner but missed their delivery preference on one multi-part question. Both handovers correctly superseded RED-11 while retaining RUN-482, step 18 and pending approval. Each arm resolved 10/10 references through the tool after rebuilding services with zero model calls. The same reference reflected updates and stopped resolving after archiving or deletion. An own-only agent could not read its parent’s reference. The final histories used 854 and 927 estimated tokens against a 2,000-token trigger.

The two compactions and seven subsequent recall questions took 16.02 → 15.13 seconds and cost $0.01588 → $0.01425. Exact reads added 58 → 52 milliseconds outside those totals. This exercises SQL and an in-process history transport. It does not measure autonomous tool choice or Orleans crash recovery.

For the four single-compaction histories, folding identical progress messages reduced total generative input from 24,192 to 6,336 tokens per arm (−73.8%). The retained histories averaged 799 and 806 tokens, up from 717 and 738 as the pointers now include recall instructions and IDs. Savings depend on repetition. The summary stage still needs extraction and generation on these histories.

## MAI-Thinking-1 preview

One pass per arm used the named Global Standard deployment, version 2026-06-01. This is a smaller sample. Compare against GPT per equal-sized pass. The [MAI chat endpoint](https://learn.microsoft.com/en-us/azure/foundry/foundry-models/how-to/use-foundry-models-mai-thinking) rejected enforced JSON schemas in a live probe. Graph extraction used prompted JSON. The eval-only memory adapter asks for JSON and validates allowed IDs locally. This comparison includes those format differences.

| Stage | Correct | Seconds | Estimated USD |
| --- | ---: | ---: | ---: |
| SQL recall | 7/7 → 7/7 | 106.04 → 46.21 | 0.05926 → 0.02690 |
| Graph ingestion, v3 directed facts | 5/6 → 3/6 | 129.63 → 129.58 | 0.15513 → 0.16305 |
| Combined answers | 6/6 → 6/6 | 117.20 → 70.09 | 0.07344 → 0.04226 |
| Compaction alone | 1/1 → 1/1 | 56.65 → 61.20 | 0.03218 → 0.03281 |
| Compaction and recall | 8/8 → 8/8 | 157.12 → 111.19 | 0.09130 → 0.06064 |

The first MAI SQL candidate recovered one Decision timeout through chat and passed the content checks. It failed the strict provider gate. The table uses the clean repeat of that arm. Both graph runs ranked the correct source first 3/3 times. The first compaction pair missed resume and historical recall on both sides. Keeping dates in titles and combining resume points with approval status fixed both in the rerun (18/18 including lifecycle). MAI with Decision used 5,536 reasoning tokens out of 6,970 output tokens on that workflow. GPT with Decision averaged 10.74 seconds and $0.00899 per equivalent workflow, compared with MAI's 111.19 seconds and $0.06064. The tested tasks offer little reason to switch defaults.

## Reproduction and accounting

Follow the [harness guide](decision-harness.md) with the same local model file and isolated SQL scopes. For each row run once with `--decisions off` and once with `--decisions required`. Set `--model default` for GPT. For MAI use `--model mai-thinking`, one iteration and `--response prompt` for graph ingestion. The local MAI alias uses the OpenAI provider at the Foundry resource's `/mai/v1` endpoint. The Decision alias is `decisions` with provider `FoundryDecision` and deployment `Decision-1.1`.

| Console | GPT arguments per arm |
| --- | --- |
| Memory | `selection-scale --iterations 3` with `--case-delay-ms 5200` on the control |
| Memory | `run --mode code --iterations 2` |
| Memory | `run --mode compact --iterations 4` |
| Memory | `run --mode continuity --iterations 1` |
| GraphRAG | `run --mode document --response schema --iterations 1 --max-documents 3 --max-chars 30000` three times |
| GraphRAG | `trace --input <report.json> --output <fresh-directory>` then count positive `StoredChecks` and forbidden edges separately |
| GraphRAG | `harness --iterations 2` |

MAI covered code, compact, graph and combined only. Run the gzip holdout separately with `--manifest src/FabrCore.Services.GraphRag.EvalConsole/corpus-relations-holdout.json --max-documents 1`. Local artifacts are in `artifacts/decision-tuned-20261230175843`. Use `final*` for graph, `stable*` for single compaction, `repeat2*` for continuity and `maiRecall2-required` for the clean retry. The other compaction and graph trials are diagnostic.

USD estimates use reported input, cached input and output per million tokens. The [GPT and Decision prices](decision-live-results.md#how-cost-and-time-were-measured) are $0.75/$0.075/$4.50 for GPT and [$0.042 per million input tokens for Decision](https://techcommunity.microsoft.com/blog/azure-ai-foundry-blog/introducing-microsoft-decision-1-1-build-faster-more-efficient-ai-applications-w/4573877). The [Azure retail meters for MAI](https://prices.azure.com/api/retail/prices?%24filter=armRegionName%20eq%20%27eastus2%27%20and%20contains%28meterName%2C%27MAI-Thinking-1%27%29) were $2/$0.20/$8. Reasoning tokens are included once in output. Estimates exclude SQL, embeddings, setup, lifecycle probes, discounts and taxes. The repeated fixtures and shared service load make these directional measurements.
