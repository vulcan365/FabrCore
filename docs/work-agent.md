# FabrCoreWorkAgent

Configure the SDK alias `work-agent` to give an owning principal a general-purpose assistant with one active objective and a durable backlog. The same class is an extension point for application agents.

## Host setup

Use persistent Orleans grain storage **and** persistent reminders. For SQL Server, configure `FabrCore:Orleans:ClusteringMode` as `SqlServer` with a stable service ID and connection string. Enable the host database and agent memory as usual. A host database connection alone does not make localhost Orleans durable.

Include the SDK assembly in the host's registry if using an explicit assembly allowlist. Configure a chat model named `default` and set its context window so the harness can compact long conversations. The planner prefers `taskworking`. Task assessments try Foundry Decision under `decisions` and then `decision`. Each role falls back independently to default chat. Complex results and the complete objective receive a separate review. Execution uses the configured agent model.

A minimal agent configuration needs no plugins or shell.

```json
{
  "Handle": "operations",
  "AgentType": "work-agent",
  "Models": "default",
  "SystemPrompt": "Help the user plan, carry out and verify operations work."
}
```

Add `Plugins`, `Tools` and `McpServers` per agent. Use `Args["_HarnessSkills"]` for a comma-separated list of published pins such as `review-evidence@1.0.0`. The owner must have those exact versions. Use `_HarnessBackgroundAgents` for a roster of additional delegates. Reconfigure the instance to reload assignments. The built-in discussion, analysis and verification agents have no business tools. Execution uses the assigned tools and delegates with the host's policies. A failed MCP connection may leave tools unavailable.

Memory uses the agent handle by default. Configure a shared memory scope only when appropriate. GraphRAG has no direct role here. This release processes message text and leaves attachment handling for later.

## Conversation and scheduling

- Give the agent an outcome. It asks for essential missing details and otherwise plans and starts. Set `Args["_plan-mode"] = "true"` to request a plan without executing it.
- Send a follow-up in the same channel. Use `Args["objectiveId"]` to identify a particular queue entry. The owning principal can send instructions through either the normal or busy path. The immediate receipt acknowledges saved input. Milestones and answers arrive separately.
- New work starts automatically when the queue is open. To review a plan before execution, ask for a plan only or set `Args["_plan-mode"] = "true"`. Resume that objective when ready. WorkAgent retries an empty draft once if the planner reports no missing input.
- Include labeled records directly in your request. WorkAgent keeps matching excerpts with the objective and applies later scope changes to the supplied facts. When paused, repeating the exact latest edit of the current or explicitly selected unstarted draft preserves its objective ID and task revisions. Send a separate resume instruction to start it.
- “Pause” and “stop” hold the entire queue, including timers. Discuss changes and edit plans while held. “Start again” or “resume” continues the saved work. “Cancel” cancels the selected objective and leaves an existing hold in place.
- “Wait 5 minutes and check again” sets one check. “Check every 5 minutes until it is done” sets a recurring interval. The worker can also call `work_wait_for_check` with a delay in seconds, a reason including the external job reference, a repeat flag and an optional read-only status tool. It checkpoints and yields the turn.
- A timed wait releases the active slot. A due check runs at a safe step boundary. After downtime or a hold, a missed series runs once. A recurring lookup uses its actual dispatch time to calculate the next deadline. If that deadline has already passed by the time the worker yields, it waits a full interval to avoid a burst of catch-up calls. Explicit new user waits start when processed. Completion and cancellation end the schedule. The stored UTC time is the earliest eligible time, with delivery subject to running work and host availability.
- When work needs a user answer, independent tasks can continue. Once blocked, the objective yields to the backlog. A reply moves it to the front without interrupting a running step.

## Recovery and effects

The versioned custom state key is `work-agent.v1`. Pending messages live in principal-scoped storage keyed by agent and generation. State includes task dependencies, results, retry counters, schedules, receipt history and pending notifications. Reset removes the inbox and starts a new generation. Ordinary reactivation restores the existing generation.

When a task is blocked, WorkAgent checks supplied facts, completed results, tool receipts and scoped memory. It gives the reviewer the assigned tool names, descriptions, parameter schemas and available background specialists. The reviewer can identify a missing input that a tool or specialist can retrieve. Only a matching, unattempted task with satisfied dependencies can reopen this way. Other tasks still need evidence of the result. Missing choices and ambiguous prior effects require separate resolution.

Before a new configured function or roster delegation runs, an independent review checks the proposed arguments against the current assignment, latest user direction and evidence. The review can allow the call, skip it when a condition is false, or defer it when evidence is missing. For a conditional approval the runtime requires a nonempty set of satisfied conditions and checks each quotation against its cited source. A withheld proposal produces no business receipt. A new message received during review prevents stale dispatch.

This review adds model calls. It relies on the model to interpret tool semantics and conditions. Give functions precise parameter descriptions and return auditable results. Enforce authorization, value constraints and other business invariants in the host or plugin itself.

Task verification checks the current assignment separately from later steps. An uncertain or negative decision score goes to the independent reviewer before replanning. A recurring check can continue even if an intermediate observation task passes. The reviewer must quote evidence from the current task and check showing that the operation is still running. WorkAgent reuses a successful lookup with the same arguments within one check, across tasks and reactivations. If the worker omits the lookup name during monitoring, this also applies to functions configured as repeat-safe. The next check can fetch a fresh result.

Tool and roster calls record intent before dispatch and save a bounded receipt after return. A crash in between can leave an unknown outcome. The agent asks for confirmation before repeating it. An in-flight external operation may complete after a stop. The agent retains the receipt and checks incoming instructions before accepting a result. Use provider-side idempotency for non-repeatable business operations. A message receipt or a model's success claim alone cannot guarantee exactly-once effects.

Use `_WorkAgentRepeatSafeTools` only for comma-separated function names safe to retry after interruption. A named polling lookup gets fresh results on each scheduled check. Never use a mutating operation for that lookup. Identical successful calls are otherwise reused within an objective. Transient errors can retry three times with increasing delays. Failed verification permits one alternative approach before escalation. Configure host usage limits for the deployment.

## Status integration

Handle `AgentMessage` in the Surface chat link's `OnMessageReceived` callback. Use the ordinary chat messages for milestones. For `_status`, display `Message` as activity and inspect UTF-8 `Data` when `DataType` is `application/vnd.fabrcore.work-status+json`.

```json
{
  "schemaVersion": 1,
  "objectiveId": "example",
  "revision": 8,
  "listRevision": 4,
  "title": "Check the review",
  "status": "scheduled",
  "held": false,
  "currentTaskId": "review",
  "nextCheckUtc": "2026-12-31T14:05:00+00:00",
  "repeatSeconds": 300,
  "checkNumber": 1,
  "checkReason": "Check review 431 until complete",
  "counts": { "total": 1, "completed": 0, "blocked": 0 },
  "tasksIncluded": true,
  "part": 1,
  "parts": 1,
  "tasks": [{ "id": "review", "title": "Check review 431", "status": "scheduled", "attempts": 1, "blockedReason": "" }]
}
```

Key by agent, channel and objective. Apply newer summary revisions independently of list revisions. Buffer one-based parts of a list revision, deduplicate retries and replace the list once all parts arrive. Keep the previous list on text-only heartbeats, unknown schemas and summaries with `tasksIncluded=false`. Request a fresh snapshot on reconnect or after a gap using `MessageType="work.status.get"` with a new message ID, the original channel and optional objective ID. The first part comes in the response and any additional parts arrive as messages.

## Extension example

```csharp
using FabrCore.Core;
using FabrCore.Sdk;
using FabrCore.Sdk.Agents;

[AgentAlias("operations-work")]
public sealed class OperationsWorkAgent(
    AgentConfiguration config, IServiceProvider services, IFabrCoreAgentHost host)
    : FabrCoreWorkAgent(config, services, host)
{
    public override async Task OnInitialize()
    {
        config.SystemPrompt ??= "Include supporting evidence in operations reports.";
        await base.OnInitialize();
    }

    public override Task<AgentMessage> OnMessage(AgentMessage message) =>
        base.OnMessage(message);

    public override Task OnEvent(EventMessage message) => base.OnEvent(message);
}
```

Forward internal wake-ups and ordinary messages to the base class. If overriding `OnMessageBusy`, forward the same controls there. Preserve the base reset behavior.

See the [evaluation runner](../src/FabrCore.WorkAgent.EvalConsole/README.md) and [validation status](evals/workagent-eval-status.md).
