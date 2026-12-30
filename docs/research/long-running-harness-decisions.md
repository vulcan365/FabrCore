# Keeping long-running FabrCore agents on course

Design recommendation based on a source review of FabrCore at `00e221f`. The pilot and decision controls below are proposals. No production outcomes were measured.

**Use the developer's first few minutes to agree on what must stay true. Recheck those conditions at the point where a wrong choice would start multiplying work.** FabrCore can keep a user informed throughout a run, but the run also needs a sensible course of action when nobody is reading.

Imagine an agent migrating a client library. The developer approves a compatibility-preserving migration and leaves. Halfway through, the agent discovers the new API cannot represent one old behavior. It silently drops support, updates the callers, assigns a specialist to revise the examples, and rewrites the tests. Every tool call might be permitted. Every todo might be complete. The developer wanted a different result.

The cheapest useful intervention is the first failing compatibility check, before the callers, examples, and tests change. Even a perfect approval screen at merge time arrives too late to prevent that rework.

## What transfers from Claude Code

[InfoQ's summary](https://www.infoq.com/news/2026/12/claude-code-playbook/) and [Lydia Hallie's Claude Code playbook](https://claude.dev/blog/rethinking-claude-code-best-practices/) describe the same guidance. The playbook divides oversight among the model, harness, and execution environment. Its most useful recommendation for FabrCore is to review small, observable acceptance criteria while the user is present and keep checking them independently as the work evolves.

| Claude Code practice | FabrCore application |
| --- | --- |
| Keep project instructions short and explain the constraints the model cannot infer. | Capture user intent, priorities, non-goals, and acceptable tradeoffs once. Let the agent revise its todos without rewriting the approved outcome. |
| Classify routine commands and enforce hard limits through policy and isolation. | Scope tools, credentials, data, and destinations to the job. Enforce authority at the service performing the operation, including when a different agent calls it. |
| Check work during execution and repeat protected checks before acceptance. | Validate the first representative result before scaling out. Require independent evidence tied to the actual output before reporting success. |
| Coordinate parallel work and separate authorship, review, and approval. | Pass each worker the relevant constraints and evidence requirements. Use a fresh reviewer for ambiguous tradeoffs. Reserve authorization for the designated principal or policy. |

The playbook's experiment with planted dangerous commands measures detection of an unsafe action. It gives no estimate of how well a classifier catches an allowed but misguided design choice. FabrCore needs to test that failure separately.

## Where the current implementation matters

| Observation in the repository | Design consequence |
| --- | --- |
| [Plan and execute instructions](../../src/FabrCore.Sdk/Harness/FabrCoreHarnessAgent.cs#L393) make todos the working plan. The [mode guide](../skills/fabrcore-harness/SKILL.md#operating-modes) allows the model to change modes. | Keep the approved constraints in versioned host state. A mode switch or todo edit cannot confer permission to change them. |
| [Loop evaluators](../../src/FabrCore.Sdk/Harness/HarnessLoopMode.cs#L12) stop checking as soon as one requests another iteration. One turn can contain many tool calls. | An extra judge at the end of the list can be skipped. Check before dispatching dependent work or invoking a consequential tool, and give a hold priority over every request to continue. |
| [Session snapshots](../../src/FabrCore.Sdk/Harness/FabrCoreHarnessResult.cs#L286) can fail without throwing. [Running delegations](../../src/FabrCore.Sdk/Harness/HarnessSessionSnapshot.cs#L39) can return as lost. A [remote timeout](../../src/FabrCore.Sdk/Harness/FabrCoreBackgroundAgent.cs#L161) stops waiting. | Persist decisions and operation status separately. A timed-out remote write may have succeeded. Reconcile with the provider before considering a retry. |
| [Surface Task](../../src/FabrCore.Surface/Ai/Tasks/SurfaceTaskHarnessAgent.cs#L126) constructs its own loop. Its [member adapter](../../src/FabrCore.Surface/Ai/Tasks/SurfaceSquadMemberAgent.cs#L25) returns prose to the coordinator. | Share the same checks across both paths. Carry task ID, decision version, outcome, and evidence references alongside the readable summary. Reject stale results. |

## Two questions that need separate answers

The [existing approval backlog](../multi-agent-harness-workflow-follow-up.md#prioritized-roadmap) already describes a durable round trip for authorizing an exact external change. Extend that work with an earlier question about direction.

1. **Which assumption should guide subsequent work?** A decision resolves an ambiguity or changes a constraint. Record the affected tasks, the evidence, and the new version of the plan. Recheck results that depended on the old answer. Preserve unrelated progress.
2. **May FabrCore perform this specific action?** A separate authorization covers an exact operation, target, arguments, owner, and expiry. Choosing a service address does not authorize dispatching a technician. Use the existing [effect recording helpers](../../src/FabrCore.Sdk/VerifiableExecution/VerifiableExecutionSdkExtensions.cs) to correlate the attempt with its result and check the resulting business state.

### When to interrupt

Start with a small set of observable events. Applications supply the domain checks. The harness enforces the response.

For the migration example, make the first milestone one old client passing the same compatibility fixture against both implementations. The worker can try an adapter within the agreed scope. If that fails, it can gather evidence and suggest a breaking change, but it cannot start converting the remaining clients. This also catches a worker that never reports its own uncertainty.

| Event | Default response when the user is away |
| --- | --- |
| An implementation choice is reversible, within scope, and passes the agreed checks. | Proceed. Include the choice in the next summary if useful. |
| A required check fails and a permitted alternative exists. | Try a bounded fix and rerun the original check. Keep the check protected from the worker. |
| Authoritative sources conflict, a fallback would weaken an agreed outcome, or multiple tasks need an unverified assumption. | Seek other authorized evidence first. If still unresolved, hold affected tasks and ask one focused question. Continue independent work within budget. |
| A prohibited action is requested, or a required authorization is absent. | Deny prohibited actions. Hold an otherwise permitted action until valid authorization arrives. Silence grants no additional authority. |
| A remote effect has an uncertain outcome. | Stop automatic retries and reconcile against the external system. |

Use a persistent progress view for routine activity. Send a card when an answer changes what work can proceed. If all remaining tasks are blocked, save the run and end the Orleans turn. A later authenticated response starts a fresh turn. Carry forward time, spend, and retry limits across resumptions. On return, show the developer what changed, what was verified, what is waiting, and what happens next.

## Pilot the service-ticket workflow

Use the [service-ticket example](../multi-agent-harness-workflow.md#service-ticket-architecture-sketch) in a read-only pilot. At kickoff the user requests a proposed visit for the affected asset, asks for the earliest qualified technician, and withholds permission to book. The agent finds that the ticket and CRM identify different sites. No authoritative asset record resolves the conflict.

> **Which site needs service for asset A17?**
>
> Ticket 482 lists North Plant. The CRM lists South Plant. The site determines the depot, technician, and arrival estimate.
>
> If you’re unsure, keep routing on hold until the account owner confirms the site. I can check entitlement and technician qualifications while routing waits. No visit will be booked.
>
> **Use North Plant** · **Use South Plant** · **Keep on hold**

Build this card in trusted application code with [Surface actions](../../src/FabrCore.Surface/Builders/SurfaceActions.cs). [Planner-generated cards](../../src/FabrCore.Surface/Services/SurfaceService.cs#L199) are display-only. Persist the decision before sending it through [principal delivery](../principal-message-relays.md). Validate the actor, request ID, allowed option, version, and expiry on the server. Duplicate replies must have one effect. If the underlying facts changed, refresh the question. A delivery receipt only confirms transport.

## What to build and measure first

1. **Observe.** Record the agreed checks, dependencies, and proposed holds in the pilot. Replay historical missteps where available. Ask developers which interventions would have changed their decisions.
2. **Enforce one hold.** Block routing on unresolved site conflicts in both harness paths. Test no reply, a restart, duplicate or stale responses, and a late worker result for the old site. Require zero routing requests using an unresolved site, continued independent checks, and one valid resumption.
3. **Add consequential actions later.** Complete the existing approval, recovery, and verification work before allowing dispatch. Simulate a timeout after a successful booking and verify that recovery never books twice.

Compare against today's behavior on the same cases. Count **dependent tasks started between the first observable contradiction and its resolution**, wasted work, final outcome correctness, and interruptions per completed job. Include ordinary cases with consistent records to catch needless holds. A system that pauses on every decision will look good on the first metric and fail the rest.
