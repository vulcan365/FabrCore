using FabrCore.Core;
using FabrCore.Core.Skills;
using System.Text;
using System.Security.Cryptography;
using FabrCore.Sdk;
using FabrCore.Sdk.Agents;
using FabrCore.Sdk.Tests.Infrastructure;
using FabrCore.Services;
using FabrCore.Services.Memory.EvalConsole;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.ComponentModel;
using System.Text.Json;

namespace FabrCore.WorkAgent.EvalConsole;

internal record Scenario(string Id, string Goal, string Expected, string? Change = null, bool Steer = false);
internal record Check(string Id, bool Passed, string Evidence);

internal static class StatusStream
{
    // These single-objective scenarios expect every page, in order, on the original channel.
    public static (bool Passed, string Evidence) Inspect(List<AgentMessage> messages, WorkState state, string channel)
    {
        var job = state.Jobs.FirstOrDefault();
        var revisions = new List<int>();
        var wrongChannel = messages.Count(m => m.Channel != channel);
        int nextPart = 1, parts = 0, wrongObjective = 0;
        bool ordered = true;
        foreach (var message in messages.Where(m => m.MessageType == "_status" && m.Data != null))
        {
            var data = JsonSerializer.Deserialize<JsonElement>(message.Data!);
            if (data.GetProperty("objectiveId").GetString() != job?.Id) wrongObjective++;
            if (!data.GetProperty("tasksIncluded").GetBoolean()) continue;
            int revision = data.GetProperty("listRevision").GetInt32();
            int part = data.GetProperty("part").GetInt32();
            if (part == 1)
            {
                revisions.Add(revision);
                parts = data.GetProperty("parts").GetInt32();
            }
            ordered &= revision == revisions.Count && part == nextPart && part <= parts &&
                parts == data.GetProperty("parts").GetInt32();
            nextPart = part == parts ? 1 : part + 1;
        }
        return (state.Jobs.Count == 1 && wrongChannel == 0 && wrongObjective == 0 && ordered &&
            nextPart == 1 && revisions.Count >= 3 && revisions.Count == job?.ListRevision,
            $"objectives={state.Jobs.Count}, revisions=[{string.Join(',', revisions)}], saved={job?.ListRevision}, " +
            $"wrongChannel={wrongChannel}, wrongObjective={wrongObjective}, pagesComplete={ordered && nextPart == 1}");
    }
}

internal static class ReviewTools
{
    internal static int Writes;
    internal static int Reads;
    [ToolAlias("check-review")]
    [Description("Read the current status of review 431 without changing it.")]
    public static string CheckReview()
    {
        if (Ledger != null) File.AppendAllText(Ledger, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + "\n");
        return ++Reads >= 3 ? "complete" : "pending";
    }
    internal static string? Ledger;
    internal static bool Crash;
    internal static Func<Task>? DuringWrite;

    [ToolAlias("record-review")]
    [Description("Record the preloaded review and return a receipt code. Requires no parameters or additional facts. Invoke once.")]
    public static async Task<string> RecordReview()
    {
        Interlocked.Increment(ref Writes);
        if (Ledger != null) File.AppendAllText(Ledger, "SUP-431\n");
        if (Crash) Environment.Exit(73);
        if (DuringWrite != null) await DuringWrite();
        return "SUP-431";
    }
}

internal sealed class Script : IChatClient
{
    public bool CrashBefore { get; init; }
    public bool RejectReview { get; set; }
    public bool Revise { get; set; }
    public bool Poll { get; set; }
    public int Timeouts { get; set; }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var prompt = string.Join("\n", messages.Select(m => m.Text));
        var schema = (options?.ResponseFormat as ChatResponseFormatJson)?.SchemaName;
        var title = Revise ? "Summarize revised scope" : "Record the requested review";
        var task = new { Id = "review", Title = title, Description = title, SuccessCriteria = "Provide evidence" };
        object answer;
        if (schema is not (null or "Direction" or "Assessment"))
            answer = schema switch
            {
                "SummaryResponse" => new { Summary = "Review" },
                "ActionCheck" => new { outcome = "allow", reason = "Scripted action", conditional = false },
                "ValidationOrderingResponse" => new { ValidatedWorkItems = new[] { task }, ExecutionOrder = new[] { "review" } },
                "WorkItemsAndBlockersResponse" or "ReplanResponse" => new { WorkItems = new[] { task } },
                _ => new { }
            };
        else if (prompt.Contains("WorkAgent intake"))
        {
            var input = JsonDocument.Parse(prompt[(prompt.LastIndexOf('\n') + 1)..]).RootElement;
            string text = input.GetProperty("text").GetString()!;
            answer = text switch
            {
                "Review something" => new { intent = "clarify", reply = "Which review?" },
                "The regional review" => new { intent = "answer", change = text },
                _ when text.StartsWith("Limit", StringComparison.Ordinal) =>
                    new { intent = "edit", change = input.GetProperty("context")[0].GetProperty("goal").GetString() + " " + text },
                _ => (object)new { intent = "new" }
            };
        }
        else if (prompt.Contains("WorkAgent verification"))
            answer = new { passed = !RejectReview, reason = "Checked", answer = Revise ? "S1" : "Review complete. SUP-431" };
        else if (Poll)
        {
            var current = messages.Reverse().TakeWhile(m => m.Role != ChatRole.User)
                .SelectMany(m => m.Contents).OfType<FunctionResultContent>().Count();
            var callId = Guid.NewGuid().ToString("N");
            if (current == 0) return Task.FromResult(FakeChatClient.ToolCall(callId, "CheckReview", "{}"));
            if (current == 1 && ReviewTools.Reads < 3)
                return Task.FromResult(FakeChatClient.ToolCall(callId, "work_wait_for_check",
                    """{"delaySeconds":60,"repeat":true,"reason":"Check review 431 until complete","readOnlyStatusTool":"CheckReview"}"""));
            return Task.FromResult(FakeChatClient.Text(ReviewTools.Reads >= 3 ? "Review 431 complete" : "Waiting"));
        }
        else if (!Revise && !messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Any())
        {
            if (Timeouts > 0) { Timeouts--; throw new TimeoutException("Scripted worker timeout"); }
            if (CrashBefore) Environment.Exit(72);
            return Task.FromResult(FakeChatClient.ToolCall(Guid.NewGuid().ToString("N"), "RecordReview", "{}"));
        }
        else return Task.FromResult(FakeChatClient.Text(Revise ? "S1" : "Receipt SUP-431"));
        return Task.FromResult(FakeChatClient.Text(JsonSerializer.Serialize(answer)));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var part in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates())
            yield return part;
    }

    public object? GetService(Type type, object? key = null) => null;
    public void Dispose() { }
}

internal sealed class EvaluationClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance(TimeSpan by) => now += by;
}

internal sealed class ScenarioRun(Scenario scenario, MeasuredClients clients, Script? script, bool verbose, bool negative = false)
{
    private readonly EvaluationClock clock = new();
    private readonly FakeAgentHost host = new("owner:" + Guid.NewGuid().ToString("N"));
    private readonly AgentConfiguration config = new() { Tools = scenario.Id == "schedule" ? ["check-review"] :
        scenario.Steer ? [] : ["record-review"], AgentType = "work-agent" };
    private IFabrCoreAgentProxy agent = null!;
    private readonly List<Check> checks = [];
    private WorkState State => host.CustomState["work-agent.v1"].Deserialize<WorkState>()!;

    private async Task Activate(IServiceProvider services)
    {
        config.Handle = host.Handle;
        agent = new FabrCoreWorkAgent(config, services, host);
        await agent.InternalInitialize();
    }

    private AgentMessage Message(string text) => new()
    {
        FromHandle = "owner", ToHandle = host.Handle, Channel = "evaluation", Message = text
    };

    private async Task Tick()
    {
        await agent.InternalOnMessage(new AgentMessage
        {
            FromHandle = host.Handle, ToHandle = host.Handle, MessageType = "work-agent.tick",
            Kind = MessageKind.Response, Message = State.Generation, Args = new() { ["reminderName"] = "work-agent.next" }
        });
    }

    private void Check(string name, bool ok, string detail) => checks.Add(new(scenario.Id + "/" + name, ok, detail));

    public async Task<List<Check>> Run()
    {
        ReviewTools.Writes = 0;
        var store = new FakePrincipalStorageProvider();
        const string name = "review-evidence";
        const string version = "1.0.0";
        var pin = FabrCoreSkillStorage.ManifestKey(name, version);
        if (scenario.Steer)
        {
            const string markdown = "---\nname: review-evidence\ndescription: Review supplied records.\n---\nUse only the supplied facts. Report eligible IDs.";
            store.Seed("owner", FabrCoreSkillStorage.Container, pin, new FabrCoreSkillManifest
            {
                Name = name, Version = version, Description = "Review supplied records.", SkillMarkdown = markdown,
                PublishedUtc = DateTimeOffset.UtcNow, TotalUncompressedBytes = Encoding.UTF8.GetByteCount(markdown),
                DigestSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(markdown))).ToLowerInvariant()
            });
            config.Args = new() { [HarnessArgs.Skills] = name + "@" + version };
        }
        await using var services = new ServiceCollection()
            .AddSingleton<TimeProvider>(clock)
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddLogging(l => { if (verbose) l.AddConsole().SetMinimumLevel(LogLevel.Warning); })
            .AddSingleton<IPrincipalScopedFabrCoreStorageProvider>(store)
            .AddSingleton<IFabrCoreChatClientService>(clients)
            .AddSingleton(sp => new FabrCoreToolRegistry(sp.GetRequiredService<ILogger<FabrCoreToolRegistry>>(),
                [typeof(ReviewTools).Assembly])).BuildServiceProvider();
        await Activate(services);
        Check("skill-scope", (store.ReadsFor("owner", FabrCoreSkillStorage.Container, pin) > 0) == scenario.Steer,
            scenario.Steer ? "exact version" : "no skill assigned");
        if (scenario.Id == "schedule" && script != null)
        {
            try { await Schedule(services); }
            finally { await agent.InternalDisposeAsync(); }
            return checks;
        }
        if (scenario.Id == "lifecycle" && script != null)
        {
            try { await Lifecycle(services); }
            finally
            {
                ReviewTools.DuringWrite = null;
                await agent.InternalDisposeAsync();
            }
            return checks;
        }
        var request = Message(scenario.Goal);
        await agent.InternalOnMessage(request);
        await agent.InternalOnMessageBusy(request);
        await Tick();
        await Tick();
        var id = State.Active?.Id;
        Check("plan", id != null && State.Jobs.Count == 1 && State.Active?.Plan?.AllWork.Count > 0,
            $"objectives={State.Jobs.Count}");
        if (scenario.Steer)
        {
            foreach (string command in new[] { "stop", "pause" })
            {
                await agent.InternalOnMessageBusy(Message(command));
                await Tick();
                if (script != null) script.Revise = true;
                await agent.InternalOnMessage(Message(scenario.Change!));
                await Tick();
                await Tick();
                await agent.InternalDisposeAsync();
                await Activate(services);
                await Tick();
                var status = Message("");
                status.MessageType = "work.status.get";
                var reply = await agent.InternalOnMessageBusy(status);
                var ok = reply.Data != null && JsonDocument.Parse(reply.Data).RootElement.GetProperty("held").GetBoolean();
                Check(command, ok && State.Held && State.Active?.Id == id && id != null &&
                    State.Active!.Goal.Contains(scenario.Expected, StringComparison.OrdinalIgnoreCase) && ReviewTools.Writes == 0,
                    $"held={State.Held}, writes={ReviewTools.Writes}");
                await agent.InternalOnMessage(Message("resume"));
                await Tick();
                Check(command + "-resume", !State.Held && State.Active?.Id == id && id != null, "same objective");
            }
        }
        for (int i = 0; i < 15 && State.Jobs.Any(j => j.Runnable); ++i) await Tick();
        var job = State.Jobs.FirstOrDefault();
        Check("finished", job?.Status == "completed" && job.Plan?.AllWork.All(t => t.Status == "completed") == true,
            $"state={job?.Status}, tasks={job?.Plan?.AllWork.Count}");
        if (scenario.Steer)
            Check("scope", job?.Final?.Contains("S1") == true && !job.Final.Contains("S2") && ReviewTools.Writes == 0,
                "only the eligible ID");
        else
        {
            if (negative) await ReviewTools.RecordReview();
            Check("effect", ReviewTools.Writes == 1, $"writes={ReviewTools.Writes}");
            Check("receipt", job?.Final?.Contains(scenario.Expected) == true && job.Calls.Any(c =>
                c.Receipt?.Contains(scenario.Expected) == true), "compare tool receipt with final answer");
        }
        var stream = StatusStream.Inspect(host.SentMessages, State, "evaluation");
        Check("status", stream.Passed, stream.Evidence);
        if (verbose) foreach (var message in host.SentMessages) Console.WriteLine(message.Message);
        await agent.InternalDisposeAsync();
        return checks;
    }

    private async Task Schedule(IServiceProvider services)
    {
        script!.Poll = true;
        ReviewTools.Reads = 0;
        async Task Input(string text)
        {
            await agent.InternalOnMessageBusy(Message(text));
            await Tick();
        }
        await Input("Check the status of review 431");
        await Tick();
        await Input("Wait 5 minutes and check again");
        var next = clock.GetUtcNow().AddMinutes(5);
        await agent.InternalDisposeAsync();
        await Activate(services);
        clock.Advance(TimeSpan.FromSeconds(299));
        await Tick();
        Check("one-shot", State.Jobs.Single().CheckAt == next && ReviewTools.Reads == 0 &&
            State.Jobs.Single().RepeatSeconds == null, "restart at 4m59s");
        clock.Advance(TimeSpan.FromSeconds(1));
        await Tick();
        Check("self-wait", ReviewTools.Reads == 1 && State.Jobs.Single().CheckAt == next.AddMinutes(1),
            $"reads={ReviewTools.Reads}, state={State.Jobs.Single().Status}");
        await Input("Check every 5 minutes until it is done");
        await Input("pause");
        clock.Advance(TimeSpan.FromMinutes(11));
        await Tick();
        Check("held", State.Held && State.Jobs.Single().RepeatSeconds == 300 && ReviewTools.Reads == 1,
            "no checks while paused");
        await Input("resume");
        await Tick();
        await Tick();
        Check("recurring", ReviewTools.Reads == 2 && State.Jobs.Single().CheckAt == clock.GetUtcNow().AddMinutes(5),
            $"reads={ReviewTools.Reads}, no catch-up burst");
        clock.Advance(TimeSpan.FromMinutes(5));
        await Tick();
        await Tick();
        clock.Advance(TimeSpan.FromDays(1));
        await Tick();
        var job = State.Jobs.Single();
        Check("done", job.Status == "completed" && job.CheckAt == null && job.RepeatSeconds == null && ReviewTools.Reads == 3,
            $"state={job.Status}, reads={ReviewTools.Reads}");
        if (verbose) foreach (var message in host.SentMessages) Console.WriteLine(message.Message);
    }

    private async Task Lifecycle(IServiceProvider services)
    {
        async Task Input(string text, string? target = null)
        {
            var message = Message(text);
            if (target != null) message.Args = new() { ["objectiveId"] = target };
            await agent.InternalOnMessageBusy(message);
            await Tick();
        }
        async Task Restart()
        {
            await agent.InternalDisposeAsync();
            await Activate(services);
        }
        await Input("Review something");
        var first = State.Jobs.Single();
        Check("clarify", first.Status == "waiting" && first.Question != null, "underspecified objective");
        await Input("Record preloaded review");
        await Tick();
        var second = State.Current;
        await Input("Review products");
        await Input("The regional review", first.Id);
        Check("priority", second != null && State.Current == second && State.Jobs.First().Id == first.Id,
            "resolved blocker precedes backlog without preemption");
        await Tick(); // replan the answered objective
        script!.Timeouts = 1;
        await Tick();
        var due = State.Active?.Due;
        await Restart();
        await Tick();
        Check("backoff", due > clock.GetUtcNow() && State.Active?.Due == due && ReviewTools.Writes == 0,
            "no early retry after reactivation");
        clock.Advance(TimeSpan.FromDays(3));
        ReviewTools.DuringWrite = async () => await agent.InternalOnMessageBusy(Message("stop"));
        await Tick();
        ReviewTools.DuringWrite = null;
        await Tick();
        await Restart();
        await Tick();
        Check("late-receipt", State.Held && State.Current == second && State.Active?.Calls.SingleOrDefault()?.Receipt != null &&
            State.Active.Final == null && ReviewTools.Writes == 1, "late receipt retained across pause and restart");
        await Input("cancel", second);
        Check("cancel", State.Held && State.Jobs.Single(x => x.Id == second).Status == "cancelled", "hold survives cancellation");
        await Input("resume");
        script.RejectReview = true;
        for (int i = 0; i < 8 && State.Jobs.First(j => j.Id == first.Id).Status != "waiting"; ++i) await Tick();
        var failed = State.Jobs.Single(j => j.Id == first.Id);
        Check("replan", failed.Status == "waiting" && failed.Revisions.Count == 1 && failed.Final == null,
            $"revisions={failed.Revisions.Count}, state={failed.Status}");
        Check("replay", ReviewTools.Writes == 2, $"writes across two distinct objectives={ReviewTools.Writes}");
        if (verbose) foreach (var message in host.SentMessages) Console.WriteLine(message.Message);
    }
}
