# Decision 1.1 live comparison

Run date 2026-12-30 UTC. The control used `--decisions off`. The candidate used `--decisions required` with the `decisions` alias resolving to the Azure deployment `Decision-1.1` (Microsoft-Decision-1.1). Both used `gpt-5.4-mini`, Global Standard, and the same prompts, limits, local SQL Server 2025 database and fixtures. Each database pass had an isolated scope. No production thresholds were changed.

**The strongest evidence for enabling Decision is in memory selection.** With the standard memory fixture it removed eight of fourteen generative selection calls while preserving every expected result. For GraphRAG it sometimes replaced taxonomy classification, but graph extraction still dominated latency. There was no reliable gain in compaction alone.

## Results

Values are control → Decision. Times and USD estimates are totals over the same number of cases. Percent changes use the control as denominator. The compaction workflow row combines the previous two rows.

| Task | Passed | Seconds | Time change | Estimated model cost | Cost change | Chat calls | Decision calls |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| GraphRAG document ingestion and retrieval | 9/9 → 9/9 | 84.88 → 83.67 | -1.4% | $0.14224 → $0.12796 | -10.0% | 21 → 18 | 6 |
| Combined graph and memory harness | 12/12 → 12/12 | 28.57 → 19.01 | -33.5% | $0.01184 → $0.00679 | -42.7% | 32 → 18 | 20 |
| SQL memory recall | 14/14 → 14/14 | 11.29 → 6.63 | -41.2% | $0.01159 → $0.00558 | -51.8% | 14 → 6 | 14 |
| SQL memory holdout | 15/16 → 16/16 | 13.24 → 4.71 | -64.4% | $0.01504 → $0.00261 | -82.7% | 16 → 2 | 16 |
| Planner answers | 13/14 → 14/14 | 21.99 → 17.96 | -18.3% | $0.01334 → $0.00928 | -30.4% | 28 → 20 | 12 |
| Compaction alone | 4/4 → 4/4 | 24.39 → 27.97 | +14.7% | $0.02521 → $0.02298 | -8.8% | 8 → 8 | 8 |
| Recall after compaction | 27/28 → 27/28 | 21.95 → 15.42 | -29.7% | $0.02266 → $0.01360 | -40.0% | 28 → 15 | 28 |
| Compaction plus recall | 31/32 → 31/32 | 46.34 → 43.39 | -6.4% | $0.04787 → $0.03658 | -23.6% | 36 → 23 | 36 |

- **GraphRAG** used three passes per side on RFC 8259, RFC 4180 and RFC 9562 with a 30,000-character limit per document and structured extraction. Timing covers ingestion. Scores cover subsequent retrieval. Both achieved Recall@3 of 100%, MRR@3 of 1.0 and 9/9 document gates. Each matched only **5/18** labeled directed facts. Those are six distinct labels repeated three times. Retrieval success does not imply complete graph extraction. All passes began with 14 taxonomy rows. The candidate made six taxonomy decisions and still needed three chat classifications. Single-batch extraction stayed generative.
- **Combined harness** used six fixed questions twice, 2,048 characters per source and live model calls. All evidence, answer, scope and budget checks passed. The candidates came from fixtures. This isolates the cost of routing, selection and answering.
- **SQL memory** measured question time after seeding and restarting the service. The code path scored retrieved content directly with the default planner setting (off). Each arm also passed all persistence and lifecycle checks. The holdout used the separate business fixture. The original holdout control hit two HTTP 429 responses. Both arms passed 16/16 then. The table uses the isolated rerun of both arms. The control missed one reviewer queue in the rerun.
- **Planner answers** used `run --mode harness --planner true`. The control missed one pending approval by saying it was unknown. A single answer difference across fourteen cases is weak evidence of an accuracy improvement.
- **Compaction** ran four histories on each side, each estimated at 3,663 tokens. All eight summaries retained RUN-482, step 18 and pending approval. Final histories averaged 717 tokens with the control and 738 with Decision. Each Decision run scored durable content and summary style but still made both generative calls. Subsequent recall missed a historical checkpoint once per arm. The full workflow passed 71/72 checks on each side including lifecycle checks.

## Stress test and diagnostic runs

For 200 shuffled headers, each side answered six questions across three iterations with two ID formats. The control selected exactly the expected set in **31/36** cases. Decision did so in **30/36**. Only **29/36** passed the strict Decision gate. One of the 144 Decision calls hit the five-second deadline, and fallback recovered the correct answer. Four failed date comparisons included the same unrelated appliance inspection alongside both correct records. These repeated failures involved the same header order. Test shortlist quality before relying on a full 200-header scan.

The control encountered 13 HTTP 429 responses and the candidate encountered four on the chat path. Total selection times were 100.05 s and 59.67 s. Reported usage cost approximately $0.18419 and $0.10419 respectively, with one timed-out request missing usage. These totals include throttling delays and different cache hit rates, so they cannot establish the underlying speed gain.

With `--mode code --planner true`, both arms passed only 2/14 direct retrieval questions (22/34 including lifecycle checks). That scorer reads only full warm memories. An index-only plan can legitimately return no full records. The harness above evaluated the actual answers with the index available. This diagnostic is excluded from the main table.

## How cost and time were measured

Each chat call uses reported input less cached tokens at $0.75 per million, cached input at $0.075 and output at $4.50. Prices came from the [Azure Retail Prices API](https://prices.azure.com/api/retail/prices?%24filter=armRegionName%20eq%20%27eastus2%27%20and%20contains%28meterName%2C%275.4%20mini%27%29) for East US 2 Global Standard. [Microsoft's Decision 1.1 pricing](https://techcommunity.microsoft.com/blog/azure-ai-foundry-blog/introducing-microsoft-decision-1-1-build-faster-more-efficient-ai-applications-w/4573877) charges $0.042 per million input tokens and includes output. Missing cache counts receive no discount. The figures exclude embeddings, SQL, setup, lifecycle checks, contract discounts and taxes. They are estimates for the measured stages.

**Cache sensitivity matters.** At full input rates, the cost changes were −1.2% for GraphRAG, +3.6% for compaction alone and −13.8% for compaction plus recall. The combined harness and default memory recall had no cache discount. Comparing cached prices alone would overstate Decision savings for GraphRAG and compaction.

Timing uses elapsed time per operation, including parallel calls and fallback. For compaction the eval records the call range before running subsequent recall checks so those costs can be separated. The test fixtures are small and repeated. Some independent suites overlapped on the same deployment. Generation length, caching and service load can change results. Treat the near-tie in GraphRAG latency as inconclusive.

## Reproduction

Use the [comparison guide](decision-harness.md) with the shared model file and run each command once with `off` and once with `required`. Run suites serially and allow quota to recover after the 200-header test.

| Console | Arguments per side |
| --- | --- |
| GraphRAG | `run --mode document --model default --response schema --iterations 1 --max-documents 3 --max-chars 30000` three times |
| GraphRAG | `harness --iterations 2` |
| Memory | `run --mode code --iterations 2` |
| Memory | `run --mode code --iterations 2 --manifest src/FabrCore.Services.Memory.EvalConsole/corpus-holdout.json` |
| Memory | `run --mode harness --planner true --iterations 2` |
| Memory | `run --mode compact --iterations 2` twice |
| Memory | `selection-scale --iterations 1` followed by `selection-scale --iterations 2` in reverse arm order |
