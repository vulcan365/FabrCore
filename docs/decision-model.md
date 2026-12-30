# Using Microsoft-Decision-1.1 with FabrCore

Adding a `FoundryDecision` model named `decisions` enables automatic scoring. The host also recognizes the older `decision` alias and prefers the plural when both are configured. Keep the regular chat and embedding aliases. Without a matching deployment the existing model choices and deterministic paths continue to work.

Add an entry like this to `ModelConfigurations` in the active configuration. Use the actual Azure deployment name for `Model` and an existing credential alias for `ApiKeyAlias`. The SDK appends `/systemone` to the provider URI. [Managed identity](skills/fabrcore-server/SKILL.md#azure-without-api-keys) also works.

```json
{
  "Name": "decisions",
  "Provider": "FoundryDecision",
  "Uri": "https://YOUR-RESOURCE.services.ai.azure.com/providers/microsoft/v1",
  "Model": "YOUR-DECISION-DEPLOYMENT",
  "ApiKeyAlias": "foundry"
}
```

Enabling this alias sends relevant queries, taxonomy descriptions, document evidence, memory records or history to that deployment. Choose a resource approved for those data. Scope checks, memory exclusions, protected history groups and final history replacement checks remain in application code.

## What changes

| Operation | Decision path | When normal processing takes over |
| --- | --- | --- |
| GraphRAG search agent and query plugin | Choose a domain by description at ≥ 0.80 confidence. A confident “none” leaves the search unfiltered by domain. | The agent can fall back to its chat classifier. The standalone plugin keeps its original unfiltered search. Explicit filters and disabled automatic classification bypass scoring. |
| Multi-batch document ingestion | Reuse a known domain and category together at ≥ 0.80 after a taxonomy cache miss. | New or uncertain topics use chat. Combined single-batch extraction and graph facts stay generative. |
| Memory retrieval | When enabled, the planner tries heuristics first, then chooses a tier at ≥ 0.80. Relevance uses one binary question per eligible memory or chunk. Scores ≥ 0.80 rank first, scores ≤ 0.20 are excluded. | For up to 64 candidates, uncertainty sends the full selection to chat. Larger scans reconcile multiple plausible hits or uncertainty across batches using just the non-rejected records. Invalid or partial responses retain the full fallback. Configured multi-memory verification still runs. Selection limits and exclusions still apply. |
| Memory extraction and consolidation | Skip extraction at ≤ 0.02 probability of durable information, contradiction review at ≤ 0.05 probability of conflict, or merging at ≥ 0.98 probability of redundancy. Archive already eligible stale records only at ≥ 0.98. | Chat writes new memories, resolves possible contradictions and merges distinct details. When scoring is unavailable the existing consolidation policy applies. |
| Persisted history compaction | The SDK and memory-aware summarizers request shorter wording at ≥ 0.95 confidence that the history is routine. Long histories use beginning, middle and end samples for this style choice only. At ≥ 0.95 coherence, complete ordered SDK handovers that already fit can bypass another reduction call. | Chat writes each handover. Memory-aware compaction folds runs of three or more identical plain-text turns for model input, preserves their count and skips the extra style call for folded histories. Uncertain cases retain normal summarization. In-turn tool compression remains deterministic. |

The SDK uses the [Foundry Decision API](https://learn.microsoft.com/en-us/azure/foundry/foundry-models/how-to/use-foundry-models-microsoft-decision). Following [Microsoft’s selection examples](https://techcommunity.microsoft.com/blog/azure-ai-foundry-blog/introducing-microsoft-decision-1-1-build-faster-more-efficient-ai-applications-w/4573877), it checks the selected label’s probability for a single choice and batches independent yes/no questions for multi-select. Local labels map back to known records. The model cannot create IDs or expand access.

The optional path uses a five-second deadline, at most four parallel requests, and a conservative 28,000 UTF-8 byte limit per serialized state plus questions. Memory batches contain up to 64 candidates. Oversized input, incomplete batches, invalid probabilities and service errors fall back as a whole. Caller cancellation and run safety stops remain effective.

## Evaluate before rollout

These thresholds are starting values. Validate them against labeled examples from the intended workload, especially corrections, dated memories, multiple relevant facts and new taxonomy. A fallback can cost an extra call. Compare recall, false omissions, archival mistakes, latency and total spend by deployment.

For a SQL-free comparison, run the same synthetic 200-header workload with two model files differing only in the optional alias.

```powershell
dotnet run --project src/FabrCore.Services.Memory.EvalConsole -- selection-scale --models baseline.json --output artifacts/baseline
dotnet run --project src/FabrCore.Services.Memory.EvalConsole -- selection-scale --models candidate.json --output artifacts/candidate
```

Both evaluation consoles record Decision calls with their alias, duration, token usage when returned, and a `decision` schema label. See the [memory](../src/FabrCore.Services.Memory.EvalConsole/README.md) and [GraphRAG](../src/FabrCore.Services.GraphRag.EvalConsole/README.md) evaluation guides for database-backed runs.
