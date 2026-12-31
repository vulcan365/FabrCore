# WorkAgent evaluations

This non-packable .NET 10 console exercises the [SDK WorkAgent](../../docs/work-agent.md). It uses synthetic business data. A scripted run needs only the normal solution restore. It obtains no model credentials and opens no SQL connection.

From the repository root, run the development set and the held-out examples separately.

```powershell
./scripts/Run-WorkAgentEvals.ps1 -Mode scripted -RoleMatrix
./scripts/Run-WorkAgentEvals.ps1 -Mode scripted -Manifest src/FabrCore.WorkAgent.EvalConsole/corpus-holdout.json
```

### Modes

| Mode | What runs | Configuration |
| --- | --- | --- |
| scripted | Real SDK proxy, harness, pinned skill, controlled models, time and tools | No service dependencies |
| harness | Live configured models against the same business fixtures with an in-memory agent host | Supply `-Models` or set `Eval__ModelConfigurationPath` to a local FabrCore configuration file |
| workflows | Live models, specialist delegation, SQL memory, history compaction, busy messages, scheduled checks and synthetic CRM and accounting plugins | Same model configuration plus `embeddings` and an isolated SQL Server 2025 database named with `WorkAgentEval` in `ConnectionStrings__WorkAgentEvalDb` |
| recovery | Child FabrCore hosts, persistent SQL reminders, abrupt exits and an external ledger | Set `ConnectionStrings__WorkAgentEvalDb` to an isolated database with WorkAgentEval in its name |
| soak | Two SQL crash scenarios followed by real-time queue, pause, resume and completion cycles on each restarted scope | Same dedicated database. `-DurationSeconds` sets the workload time per scope, default 3600 |

```powershell
./scripts/Run-WorkAgentEvals.ps1 -Mode harness -Decisions auto -TaskWorking off -Iterations 2
./scripts/Run-WorkAgentEvals.ps1 -Mode workflows -Decisions required -TaskWorking off -TimeoutSeconds 900
./scripts/Run-WorkAgentEvals.ps1 -Mode recovery -TimeoutSeconds 600
./scripts/Run-WorkAgentEvals.ps1 -Mode soak -DurationSeconds 3600 -TimeoutSeconds 8400
```

Use environment variables or the ignored `appsettings.local.json` next to the project for private settings. Rebuild after editing settings. Each SQL run creates fresh evaluation identities in the supplied database, initializes schemas and leaves rows for inspection. Use a disposable database. Recovery and soak use scripted chat and synthetic embeddings. Allow those test hosts to bind the Orleans ports. Only the child process is intentionally terminated.

### Live workflows

The default [workflow manifest](corpus-workflows.json) supplies user requests. Each ID selects a fixture with independent checks in `WorkflowRun.cs`. A subset manifest can select individual cases. This mode sends synthetic data to configured models and can incur model and embedding costs. The `routing` case needs a 1536-dimensional embeddings deployment. Other cases can run without SQL. To isolate the two plugin cases in PowerShell, use a new path for the subset file.

```powershell
$cases = Get-Content src/FabrCore.WorkAgent.EvalConsole/corpus-workflows.json -Raw | ConvertFrom-Json
$subset = Join-Path ([IO.Path]::GetTempPath()) ("crm-" + [guid]::NewGuid() + ".json")
ConvertTo-Json -InputObject @($cases | Where-Object id -In 'collections','cleared') | Set-Content $subset
./scripts/Run-WorkAgentEvals.ps1 -Mode workflows -Manifest $subset
```

| Case | Evidence required |
| --- | --- |
| collections | Resolve the correct Cedar branch using CRM. Join to accounting using the per-run key. Apply posted payment and credit, exclude pending payment, disputed, settled and future invoices. Check exactly one internal CRM follow-up for D101, owner O4 and USD 775 against its returned receipt. |
| cleared | Look up the Phoenix branch and verify that a settled invoice, a dispute and the exact 30-day boundary produce zero writes. |
| freight | Dispatch a real background request to the rates specialist. It has private carrier quotes and a per-run reference. Check the delegate receipt, deadline, carrier, calculated cost and final reference. |
| redirect | Hold the stock read open until a busy message changes the destination and quantity. Recreate the proxy before draining that message. Verify the same objective, revised plan and exactly one West reservation. |
| export | A large synthetic validation log triggers the SDK history compactor with a reduced budget. Check stored handover and token reduction, a five-minute worker wait, early wakeup after reactivation, pause across two intervals, one overdue poll, final receipt and timer cleanup. |
| routing | Seed conflicting policies in separate SQL memory scopes. A fresh service provider must recall the correct policy, filter the cases and return the scope-specific code. |

The two plugins derive from `FabrCorePlugin` and load through the regular agent configuration. Their ledger is local to each case. No CRM or accounting credentials are needed. The in-memory host delivers ticks using a controlled clock and routes the specialist request to a separate live model session. This exercises the WorkAgent scheduling and reactivation logic. The recovery mode separately checks Orleans reminder delivery after a real process restart.

`-TaskWorking` and `-Decisions` accept `auto`, `off` and `required`. `-RoleMatrix` runs all four off/required pairs. Required roles must be configured and observed. The scripted clients emulate present and missing roles. The live mode uses billable model calls. The console itself accepts lower-case kebab-case options including `--manifest`, `--models`, `--output`, `--iterations`, `--timeout-seconds` and `--duration-seconds`. Use `--verbose` only for local troubleshooting as it prints model-generated text.

### Scoring and review

For the single-objective cases, `status` and `delivery` record the sequence of task-list revisions, the saved revision, the objective count, any channel or objective mismatches and whether pages arrived in order. The last delivered list must match the checkpoint. The export case records elapsed seconds and check numbers for the poll ledger. A successful run shows `seconds=[0,300,960]` and `checks=[0,1,2]`. The third read occurs on resume after an eleven-minute pause. Run `recovery` separately to check elapsed wall time and SQL reminder delivery.

In each case file, `responseSchemaName: "ActionCheck"` identifies a pre-dispatch review. `proposedOutcome` records the model's recommendation (`allow`, `skip`, `defer` or `unknown`). The runtime also checks the supporting quotations and whether the user has changed direction. Confirm the actual effect using the independent ledger checks. A denied proposal should leave no successful receipt.

The two manifests contain a receipt task and a revision task. The runner checks the synthetic write count, recorded receipt, final scope, task changes, routing, skill assignment and model calls. Scripted mode adds controlled failures, unanswered questions, backlog ordering, interruptions, a late tool receipt and timed checks. The simulated days are time jumps, not elapsed time. The SQL ledger distinguishes a crash before dispatch, a crash after a write and a restart during a scheduled check.

The wrapper writes `matrix.json` and one directory per role pair under `artifacts/workagent-evals`. Each directory contains `report.md`, `report.json` and case evidence. Reports omit credentials, raw prompts and model output. Treat custom manifests and SQL ledger directories as private test data. Each run records the benchmark version and the exact manifest hash. Exit codes are 0 for pass, 1 for setup or incompatible reports, 2 for failed checks and 130 for cancellation.

To exercise the scorer independently, inject an extra ledger write and compare. Use fresh output directories.

```powershell
$project = 'src/FabrCore.WorkAgent.EvalConsole'
dotnet run --project $project -- run --output artifacts/workagent-evals/reference
dotnet run --project $project -- run --negative-control --output artifacts/workagent-evals/duplicate
dotnet run --project $project -- compare --baseline artifacts/workagent-evals/reference/report.json --candidate artifacts/workagent-evals/duplicate/report.json
```

The last two commands should exit 2. Compare rejects incomplete or mismatched runs. The wrapper accepts `-Baseline` or reads a map from mode and role key to repository-relative report path in `baselines.json`. For example, `scripted-off-required` means decisions off and taskworking required. Missing baselines generate a warning. Review evidence before changing this map. No run promotes itself.

See [evaluation status](../../docs/evals/workagent-eval-status.md), [agent evaluation guidance](../../docs/agent-eval.md) and [decision harness notes](../../docs/evals/decision-harness.md).
