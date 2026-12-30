# Evaluating Decision with GraphRAG and memory

See the [tuned runs and MAI comparison](decision-tuned-results.md) for current results.
The [first live Decision 1.1 comparison](decision-live-results.md) covers SQL retrieval,
GraphRAG ingestion, agent answers, compaction and 200-header stress tests.

Use the same model file and chat deployment for both runs. The [Decision model
guide](../decision-model.md) describes how to configure a FoundryDecision deployment.
Keep keys and per-run reports out of version control.

| Mode | Behavior |
| --- | --- |
| `--decisions auto` (default) | Uses the optional alias when available. A pass alone says nothing about Decision coverage. |
| `--decisions off` | Removes the two FoundryDecision aliases from the run's in-memory configuration. The file stays unchanged. |
| `--decisions required` | Requires a `decisions` or `decision` alias, at least one call, valid responses and no Decision errors. Check the deployment field to identify the actual model. |

Missing required configuration exits with code 1. A failed evaluation exits with
code 2. Valid but uncertain answers can still cause chat fallback. The report
uses the SDK parser and records task, question count, latency, reported tokens,
errors, domain confidence and counts of memory relevance scores between 0.2 and 0.8.
The raw calls list includes both providers. Filter on `ResponseSchemaName == "decision"`
to separate Decision traffic. Missing token usage is unknown.

## Run a paired comparison

From the repository root in PowerShell, replace the example path with your local model file.

```powershell
$models = 'C:\path\to\fabrcore.json'
./scripts/Run-DecisionHarnessEvals.ps1 -Models $models -Iterations 2 -MemoryCharacters 2048 -GraphCharacters 2048
```

The script runs the required candidate first to catch missing configuration before
spending on the baseline. It saves `comparison.json` and both detailed reports
under `artifacts/combined-eval`. Each case has its own session. Check failed
case IDs, expected and selected memory titles, evidence, answers, scope checks
and context lengths. Then compare routing chat calls, Decision calls, tokens by
provider and elapsed time. Price each deployment separately using your own rates.
Repeat with the same budgets to assess variability. The run order can affect
cache and latency results.

For a standalone baseline or a deployment without Decision, run

```powershell
dotnet run --project src/FabrCore.Services.GraphRag.EvalConsole -- harness --decisions off --iterations 2
```

The six questions cover a preference, a graph owner, a combined answer, a
corrected batch with a release policy, a dated snapshot and an unknown fact.
The production selector, domain classifier, context providers and harness run
against fixed memory headers and hybrid search results. Forbidden chunks and
cross-scope edges contain a canary. A correct answer cannot compensate for
missing evidence or a leaked canary. Required mode checks memory scoring on
every question and domain scoring on the four single-part questions.
Compound questions bypass the single-domain filter to avoid losing evidence.
These fixtures isolate routing and answer quality. They do not measure embedding
recall, SQL performance, ingestion quality or long-session behavior.

## Other evaluations

```powershell
# No SQL or embeddings. Each selection must score all 200 headers in four batches.
dotnet run --project src/FabrCore.Services.Memory.EvalConsole -- selection-scale --models $models --decisions required --iterations 1

# Use an existing evaluation database. The runs retain their scoped rows.
./scripts/Run-MemoryEvals.ps1 -Models $models -Decisions required -Planner -Modes harness,compact -MemoryCharacters 2048
dotnet run --project src/FabrCore.Services.GraphRag.EvalConsole -- run --mode document --models $models --decisions required
```

Repeat with `off` to establish controls. For memory, the existing matrix covers
code, tools, extraction, compaction, harness answers and holdout retrieval.
Use `-Modes continuity` separately to exercise two compactions, an instruction
change, tool reads after restart and reference checks across scopes and lifecycle
changes. For large selection tests, `--case-delay-ms 5200` adds an optional
cooldown outside the measured time.
For GraphRAG, review directed facts, forbidden edges, Recall@3, MRR@3 and
isolation. Use multi-batch documents for ingestion routing. Vector-only or
fully cached passes may never reach Decision. For SQL-backed runs and the
other memory experiments, the required gate applies across the run. Inspect
the task list before attributing any gain to a specific stage.

## Using both sources in a host

Register GraphRAG and memory services, then configure the harness using scopes
already authorized for the current caller. Create new options when that
authorization changes.

```csharp
var options = new FabrCoreHarnessOptions()
    .WithMemory(memory, maxContextCharacters: 2048)
    .WithGraphRag(services, allowedScopes, limit: 3, maxContextCharacters: 2048);
```

The example adds per-turn recall only. For a memory-enabled agent that also
needs recall markers in persisted history, replace the `WithMemory` call with
`WithMemoryLifecycle(memory, services, includeTools: true, maxContextCharacters: 2048)`.
Use `includeTools: false` for automatic context without tool access. Ordinary
history receives no markers.

GraphRAG is opt-in. The provider uses scoped hybrid search with one graph hop.
It verifies both edge endpoints and bounds graph text separately from memory.
Use the application's normal authorization checks to construct the scope list.

## Initial observations

With Decision disabled, the local `gpt-5.4-mini` run originally passed 5/6.
Choosing Releases for the combined preference and ownership question discarded
the Services edge. Skipping domain classification for compound questions
produced the following small-sample results.

| Run | Passed | Chat calls | Input tokens | Output tokens | Wall time |
| --- | ---: | ---: | ---: | ---: | ---: |
| Original | 5/6 | 18 | 6789 | 303 | 15.42 s |
| Tuned, first pass | 6/6 | 16 | 6429 | 246 | 13.20 s |
| Tuned, second pass | 6/6 | 16 | 6429 | 249 | 11.90 s |

At the time of this initial simulation the sample configuration had no Decision alias. A loopback test with scripted
answers verified that confident scores used ten Decision calls and six final
chat calls. Setting all 24 relevance scores to 0.5 added six chat selections.
These simulations verify routing only. The live comparisons above use a configured deployment.
