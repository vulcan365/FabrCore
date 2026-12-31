using System.ComponentModel;
using System.Text.Json;
using FabrCore.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FabrCore.Sdk.Agents;

/// <summary>Runs one durable objective at a time. Forward framework messages to base in derived agents.</summary>
[AgentAlias("work-agent")]
[Description("Plans, performs and verifies multi-step work with a persistent backlog.")]
[FabrCoreCapabilities("Clarify objectives, delegate tasks, revise plans, pause and resume work.")]
public partial class FabrCoreWorkAgent : FabrCoreAgentProxy
{
    private const string Key = "work-agent.v1";
    private const string Timer = "work-agent.next";
    private const string Reminder = "work-agent.recover";
    private const string WakeType = "work-agent.tick";
    private readonly SemaphoreSlim intake = new(1, 1);
    private readonly SemaphoreSlim runner = new(1, 1);
    private readonly TimeProvider clock;
    private readonly IPrincipalScopedFabrCoreStorageProvider storage;
    private WorkState state = new();
    private volatile WorkState published = new();
    private volatile bool pending;
    private volatile bool interrupt;
    private volatile CancellationTokenSource? step;
    private bool armed;
    private bool dirty;
    private string Owner => fabrcoreAgentHost.GetUserHandle();
    private string InboxKey => $"{fabrcoreAgentHost.GetHandle()}/{state.Generation}";

    public FabrCoreWorkAgent(AgentConfiguration config, IServiceProvider serviceProvider,
        IFabrCoreAgentHost fabrcoreAgentHost) : base(config, serviceProvider, fabrcoreAgentHost)
    {
        storage = serviceProvider.GetRequiredService<IPrincipalScopedFabrCoreStorageProvider>();
        clock = serviceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
    }

    public override async Task OnInitialize()
    {
        if (string.IsNullOrWhiteSpace(Owner))
            throw new InvalidOperationException("WorkAgent requires a principal-owned handle.");
        var saved = await TryGetStateAsync<WorkState>(Key);
        if (!saved.Succeeded || saved.ValueKind == JsonValueKind.Null || saved.Value is { Version: not 1 }
            || saved.Value is { } prior && (prior.Jobs == null || string.IsNullOrEmpty(prior.Generation)
                || prior.Jobs.Exists(j => j.Owner != Owner || j.Status == "scheduled" && j.CheckAt == null)
                || prior.Current != null && prior.Active == null))
            throw new InvalidDataException("Unreadable WorkAgent checkpoint. Preserve it for recovery.", saved.Error);
        state = saved.Value ?? new WorkState();
        await ConfigureAsync();
        pending = (await ReadInbox()).Count > 0;
        if (saved.Value == null) await Save();
        else Publish();
        if (HasWork)
        {
            await Arm();
            Schedule();
        }
    }

    public override async Task OnReset()
    {
        fabrcoreAgentHost.UnregisterTimer(Timer);
        await fabrcoreAgentHost.UnregisterReminder(Reminder);
        await storage.DeleteAsync(Owner, Key, InboxKey);
        await base.OnReset();
    }

    public override Task OnEvent(EventMessage message) => base.OnEvent(message);
    public override Task<AgentMessage> OnMessage(AgentMessage message) => Receive(message);
    public override Task<AgentMessage> OnMessageBusy(AgentMessage message) => Receive(message);

    private bool HasWork => pending || dirty || state.Outbox.Count != 0 ||
        state.Jobs.Any(x => x.PendingEdit != null || (!state.Held && (x.Runnable || x.CheckAt != null)));

    private async Task Arm()
    {
        if (armed) return;
        await fabrcoreAgentHost.RegisterReminder(Reminder, WakeType, state.Generation,
            TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        armed = true;
    }

    private void Schedule()
    {
        var now = clock.GetUtcNow();
        var copy = published;
        var next = copy.Jobs.Where(j => j.PendingEdit != null).Select(j => j.Due ?? now);
        if (!copy.Held)
        {
            if ((copy.Active ?? copy.Jobs.Find(j => j.Runnable)) is { } active)
                next = next.Append(active.Due ?? now);
            next = next.Concat(copy.Jobs.Where(j => j.CheckAt.HasValue && j.PendingEdit == null).Select(j => j.CheckAt!.Value));
        }
        var due = next.DefaultIfEmpty(now).Min();
        var delay = !pending && due > now ? due - now : TimeSpan.FromMilliseconds(50);
        fabrcoreAgentHost.RegisterTimer(Timer, WakeType, state.Generation,
            delay > TimeSpan.FromDays(30) ? TimeSpan.FromDays(30) : delay, Timeout.InfiniteTimeSpan);
    }

    private async Task<List<Input>> ReadInbox() =>
        await storage.GetAsync<List<Input>>(Owner, Key, InboxKey) is { } entries ? [..entries] : [];

    private async Task<AgentMessage> Receive(AgentMessage message)
    {
        var response = message.Response();
        if (message.FromHandle == fabrcoreAgentHost.GetHandle() && message.MessageType == WakeType
            && message.Message == state.Generation && message.Kind == MessageKind.Response
            && message.Args?.GetValueOrDefault("reminderName") is Timer or Reminder)
        {
            await Tick();
            return response;
        }
        if (message.FromHandle != Owner)
        {
            response.Message = "Only the owning principal can control this work queue.";
            return response;
        }

        var input = new Input(message.Id, Owner, message.Channel, message.Message?.Trim() ?? "",
            message.Args?.GetValueOrDefault("objectiveId"),
            bool.TryParse(message.Args?.GetValueOrDefault(HarnessMessageArgs.PlanMode), out var plan) && plan);
        if (message.MessageType == "work.status.get")
            return await Snapshot(message, input);
        if (input.Text.Length == 0)
        {
            response.Message = "Describe the work or ask about an existing objective.";
            return response;
        }
        await intake.WaitAsync();
        try
        {
            var inbox = await ReadInbox();
            if (published.Handled.Contains(input.Key) || inbox.Exists(x => x.Key == input.Key))
            {
                response.Message = "This message has already been received.";
                return response;
            }
            await Arm();
            inbox.Add(input);
            await storage.UpsertAsync(Owner, Key, InboxKey, inbox);
            pending = true;
            if (Control(input.Text) is "pause" or "cancel" || TimedControl(input.Text)?.Intent == "wait")
            {
                interrupt = true;
                try { step?.Cancel(); }
                catch (ObjectDisposedException) { }
            }
            Schedule();
            response.Message = interrupt ? "Instruction saved. Checking outstanding work." :
                "Message saved. I’ll review it against the current plan.";
            return response;
        }
        finally { intake.Release(); }
    }

    // Only Tick and its awaited continuations mutate the plan. Busy callers see an immutable copy.
    private void Publish() => published = JsonSerializer.Deserialize<WorkState>(JsonSerializer.SerializeToUtf8Bytes(state))!;

    private async Task Save()
    {
        dirty = true;
        SetState(Key, state);
        await FlushStateAsync();
        Publish();
        dirty = false;
    }

    private async Task Tick()
    {
        if (!await runner.WaitAsync(0)) return;
        try
        {
            if (dirty) await Save();
            if (pending) await DrainOne();
            else if (!interrupt)
            {
                await Deliver();
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5), clock);
                step = timeout;
                try { await Advance(timeout.Token); }
                finally { step = null; }
            }
            await Deliver();
            await intake.WaitAsync();
            try
            {
                if (HasWork) Schedule();
                else
                {
                    await fabrcoreAgentHost.UnregisterReminder(Reminder);
                    armed = false;
                }
            }
            finally { intake.Release(); }
        }
        catch (Exception ex)
        {
            // The persistent reminder retries even when the timer or storage is unavailable.
            logger.LogError(ex, "WorkAgent could not complete its checkpoint or delivery");
        }
        finally { runner.Release(); }
    }

    private async Task DrainOne()
    {
        Input? input;
        await intake.WaitAsync();
        try
        {
            var entries = await ReadInbox();
            input = entries.FirstOrDefault();
        }
        finally { intake.Release(); }

        if (input != null && !state.Handled.Contains(input.Key))
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60), clock);
            try { await Apply(input, limit.Token); }
            catch (Exception ex) when (!dirty)
            {
                logger.LogWarning(ex, "WorkAgent could not interpret message {Id}", input.Id);
                Chat(input.Channel, "I could not interpret that message. Please clarify the instruction.");
            }
            state.Handled.Add(input.Key);
            if (state.Handled.Count > 512) state.Handled.RemoveAt(0);
            await Save();
        }

        await intake.WaitAsync();
        try
        {
            var entries = await ReadInbox();
            entries.RemoveAll(i => state.Handled.Contains(i.Key));
            await storage.UpsertAsync(Owner, Key, InboxKey, entries);
            pending = entries.Count != 0;
            interrupt = entries.Exists(i => Control(i.Text) is "pause" or "cancel");
        }
        finally { intake.Release(); }
    }

    protected override Dictionary<string, string>? GetCustomHealthMetrics(HealthDetailLevel detailLevel)
    {
        var copy = published;
        var metrics = base.GetCustomHealthMetrics(detailLevel) ?? [];
        metrics["WorkAgent"] = copy.Held ? "paused" : copy.Active?.Status ??
            (copy.Jobs.Any(j => j.CheckAt != null) ? "scheduled" : "idle");
        metrics["Queued"] = copy.Jobs.Count(x => x.Status == "queued").ToString();
        metrics["Remaining"] = (copy.Active?.Plan?.AllWork.Count(x => x.Status != "completed") ?? 0).ToString();
        return metrics;
    }
}
