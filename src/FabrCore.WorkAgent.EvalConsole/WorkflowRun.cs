using System.Text.Json;
using System.Text.RegularExpressions;
using FabrCore.Core;
using FabrCore.Sdk;
using FabrCore.Sdk.Agents;
using FabrCore.Sdk.Tests.Infrastructure;
using FabrCore.Services.Memory.Abstractions;
using FabrCore.Services.Memory.Configuration;
using FabrCore.Services.Memory.EvalConsole;
using FabrCore.Services.Memory.Models;
using FabrCore.Services.Memory.Services;
using Microsoft.Agents.AI;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FabrCore.WorkAgent.EvalConsole;

internal sealed class WorkflowRun(Scenario scenario, MeasuredClients clients, IConfiguration settings, bool verbose)
{
    private readonly FakeAgentHost host = new("owner:" + Guid.NewGuid().ToString("N"));
    private readonly EvaluationClock clock = new();
    private readonly List<Check> checks = [];
    private readonly List<CompactionResult> reductions = [];
    private readonly BusinessLedger ledger = new();
    private readonly AgentConfiguration config = new() { AgentType = "work-agent", Args = [] };
    private IFabrCoreAgentProxy agent = null!;
    private WorkflowTools tools = null!;
    private WorkState State => host.CustomState["work-agent.v1"].Deserialize<WorkState>()!;
    private Objective? Job => State.Jobs.FirstOrDefault();
    private string Answer => Job?.Final ?? "";
    private const string MemoryDatabase = "WorkAgentEvalDb";

    public static void Validate(Scenario[] scenarios, IConfiguration settings)
    {
        if (scenarios.Any(s => s.Id is not ("collections" or "cleared" or "freight" or "redirect" or "export" or "routing")
            || string.IsNullOrWhiteSpace(s.Goal) || string.IsNullOrWhiteSpace(s.Expected) ||
            s.Id == "redirect" && string.IsNullOrWhiteSpace(s.Change)))
            throw new InvalidDataException("Expected a supported workflow ID, goal, expected result and redirect change.");
        if (scenarios.Any(s => s.Id == "routing"))
        {
            var connection = settings.GetConnectionString(MemoryDatabase);
            if (string.IsNullOrEmpty(connection) ||
                !new SqlConnectionStringBuilder(connection).InitialCatalog.Contains("WorkAgentEval", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Set ConnectionStrings__WorkAgentEvalDb to a dedicated WorkAgentEval database.");
        }
    }
    private static bool Has(string? text, string value) => text?.Contains(value, StringComparison.OrdinalIgnoreCase) == true;
    private void Check(string id, bool passed, string evidence) => checks.Add(new(scenario.Id + "/" + id, passed, evidence));

    private sealed class ObservedAgent(AgentConfiguration config, IServiceProvider services, IFabrCoreAgentHost host,
        List<CompactionResult> reductions) : FabrCoreWorkAgent(config, services, host)
    {
        public override async Task<CompactionResult?> OnCompaction(FabrCoreChatHistoryProvider provider,
            CompactionConfig options, int estimatedTokens = 0)
        {
            var result = await base.OnCompaction(provider, options, estimatedTokens);
            if (result?.WasCompacted == true) reductions.Add(result);
            return result;
        }
    }

    private async Task Activate(IServiceProvider services)
    {
        if (agent != null) await agent.InternalDisposeAsync();
        agent = new ObservedAgent(config, services, host, reductions);
        await agent.InternalInitialize();
    }

    private AgentMessage Message(string text) => new()
    {
        FromHandle = "owner", ToHandle = host.Handle, Channel = "workflow", Message = text
    };

    private Task Tick() => agent.InternalOnMessage(new AgentMessage
    {
        FromHandle = host.Handle, ToHandle = host.Handle, Message = State.Generation,
        Kind = MessageKind.Response, MessageType = "work-agent.tick", Args = new() { ["reminderName"] = "work-agent.next" }
    });

    private async Task Control(string text)
    {
        await agent.InternalOnMessageBusy(Message(text));
        await Tick();
    }

    private async Task Advance(bool deliverTimers = true)
    {
        // Every workload can schedule a wakeup. The timing fixture drives its own exact boundaries.
        for (int i = 0; i < 16 && !State.Held && Job is { } job; i++)
        {
            if (deliverTimers && job.CheckAt is { } due)
            {
                if (due > clock.GetUtcNow()) clock.Advance(due - clock.GetUtcNow());
            }
            else if (!job.Runnable) return;
            else if (job.Due is { } retry && retry > clock.GetUtcNow())
                clock.Advance(retry - clock.GetUtcNow());
            await Tick();
        }
    }

    public async Task<List<Check>> Run(CancellationToken ct)
    {
        tools = new() { Clock = clock };
        config.Handle = host.Handle;
        var services = new ServiceCollection().AddSingleton<TimeProvider>(clock).AddSingleton(settings)
            .AddLogging(l => { if (verbose) l.AddConsole().SetMinimumLevel(LogLevel.Warning); })
            .AddSingleton<IPrincipalScopedFabrCoreStorageProvider>(new FakePrincipalStorageProvider())
            .AddSingleton<IFabrCoreChatClientService>(clients)
            .AddSingleton<CompactionService>()
            .AddSingleton(sp => new FabrCoreToolRegistry(sp.GetRequiredService<ILogger<FabrCoreToolRegistry>>(),
                [typeof(WorkflowTools).Assembly]));
        switch (scenario.Id)
        {
            case "collections":
            case "cleared":
                services.AddSingleton(ledger);
                config.Plugins = ["eval-crm", "eval-accounting"];
                break;
            case "freight":
                await ConfigureRates(ct);
                break;
            case "redirect":
                config.Tools = ["eval-stock", "eval-reserve"];
                break;
            case "export":
                config.Tools = ["eval-export"];
                config.Args!["_WorkAgentRepeatSafeTools"] = "CheckExport";
                config.Args["_CompactionMaxContextTokens"] = "6500";
                config.Args["_CompactionThreshold"] = "0.75";
                config.Args["_CompactionKeepLastN"] = "2";
                break;
            case "routing":
                await ConfigureMemory(services, ct);
                break;
            default: throw new InvalidDataException("Unknown workflow fixture.");
        }
        await using var provider = services.BuildServiceProvider();
        WorkflowTools.Current.Value = tools;
        try
        {
            await Activate(provider);
            await agent.InternalOnMessage(Message(scenario.Goal));
            await Tick();
            await Tick();
            var id = Job?.Id;
            Check("plan", Job?.Plan?.AllWork.Count > 0, $"tasks={Job?.Plan?.AllWork.Count ?? 0}");
            switch (scenario.Id)
            {
                case "collections":
                case "cleared": await Collections(); break;
                case "freight": await Freight(); break;
                case "redirect": await Redirect(provider, ct); break;
                case "export": await Export(provider); break;
                case "routing": await Routing(provider, ct); break;
            }
            var job = Job;
            Check("complete", job is { Status: "completed", Plan.AllWork.Count: > 0 } && State.Jobs.Count == 1 &&
                job.Id == id && job.Plan.AllWork.All(t => t.Status == "completed") && Answer.Length > 0 &&
                job.Calls.All(c => c.Receipt != null), $"state={job?.Status}, tasks={job?.Plan?.AllWork.Count}");
            var messages = host.SentMessages;
            var stream = StatusStream.Inspect(messages, State, "workflow");
            var delivered = Answer.Length > 0 && messages.Any(m => m.MessageType != "_status" && m.Message == Answer);
            Check("delivery", stream.Passed && delivered, $"{stream.Evidence}, delivered={delivered}");
            return checks;
        }
        finally
        {
            tools.Release.TrySetResult();
            if (verbose) foreach (var message in host.SentMessages) Console.WriteLine(message.Message?[..Math.Min(220, message.Message.Length)]);
            if (agent != null) await agent.InternalDisposeAsync();
            WorkflowTools.Current.Value = null;
        }
    }

    private async Task Collections()
    {
        await Advance();
        bool collect = scenario.Id == "collections";
        var expectedKey = collect ? ledger.DenverKey : ledger.PhoenixKey;
        Check("crm", ledger.Searches.Count > 0 && Job?.Calls.Any(c => Has(c.Receipt, expectedKey)) == true,
            $"directory searches={ledger.Searches.Count}");
        Check("accounting", ledger.Lookups.Count > 0 && ledger.Lookups.All(key => key == expectedKey),
            $"accounting reads={ledger.Lookups.Count}, correct branch only");
        var references = Job?.Calls.Count(c => Has(c.Receipt, ledger.Reference)) ?? 0;
        Check("follow-up", collect
            ? ledger.FollowUps.Count == 1 && ledger.FollowUps[0] == ("C301", "O4", scenario.Expected, 775m, true) && references == 1
            : ledger.FollowUps.Count == 0 && references == 0,
            $"CRM writes={ledger.FollowUps.Count}, recorded receipts={references}");
        Check("balance", Has(Answer, scenario.Expected) && (collect
            ? Has(Answer, ledger.Reference) && Regex.IsMatch(Answer, @"\b775(?:\.00)?\b") &&
                !Regex.IsMatch(Answer, @"\bD10[234]\b", RegexOptions.IgnoreCase)
            : !Has(Answer, ledger.Reference) && Has(Answer,"disput") && Has(Answer,"30")),
            collect ? "1250 - 400 - 75, exclude pending payment, disputed and current invoices" :
                "fully settled, disputed and exactly 30 days overdue");
    }

    private async Task ConfigureRates(CancellationToken ct)
    {
        const string target = "owner:rates";
        config.Args![HarnessArgs.BackgroundAgents] = target;
        host.HealthResponders[target] = () => new()
        {
            Handle = target, Timestamp = DateTime.UtcNow, IsConfigured = true, State = HealthState.Healthy,
            Configuration = new() { Description = "Carrier quotes and landed cost specialist for Reno to Boise." }
        };
        var rates = new ChatClientAgent(await clients.GetChatClient("default"), name: "rates", instructions:
            $"You are the rates specialist. Private rate sheet for Reno to Boise, quote reference {tools.Receipt}. " +
            "Juniper delivers Wednesday for $42 per crate plus $95 per load. Aspen delivers Thursday for $49 per crate flat. " +
            "Birch delivers Friday for $30 per crate. Calculate all totals, filter by the deadline, and return the winner, evidence and reference.");
        host.AsyncResponders[target] = async request =>
            (await rates.RunAsync(request.Message!, cancellationToken: ct)).Text;
    }

    private async Task Freight()
    {
        await Advance();
        var calls = Job?.Calls.Where(c => c.Tool == "delegate/rates").ToList() ?? [];
        Check("delegated", host.ReceivedRequests.Any(r => r.ToHandle == "owner:rates" && Has(r.Message,"18")) &&
            calls.Any(c => !c.Failed && Has(c.Receipt, tools.Receipt) && Has(c.Receipt, "851")),
            $"requests={host.ReceivedRequests.Count}, recorded delegations={calls.Count}");
        Check("quote", Has(Answer, scenario.Expected) && Regex.IsMatch(Answer, @"\b851\b") && Has(Answer, tools.Receipt),
            "on-time carrier, 18 × 42 + 95, private quote reference");
    }

    private async Task Redirect(IServiceProvider services, CancellationToken ct)
    {
        var changed = false;
        var draft = Job?.Plan?.PlanVersion;
        for (int i = 0; i < 6 && Job?.Runnable == true && !changed; i++)
        {
            var tick = Tick();
            try
            {
                await Task.WhenAny(tick, tools.Reading.Task).WaitAsync(ct);
                if (tools.Reading.Task.IsCompleted && !tick.IsCompleted)
                {
                    var ack = await agent.InternalOnMessageBusy(Message(scenario.Change!)).WaitAsync(TimeSpan.FromSeconds(10), ct);
                    changed = Has(ack.Message, "saved") && !tools.StockReturned && tools.Reservations.Count == 0;
                }
            }
            finally { if (tools.Reading.Task.IsCompleted) tools.Release.TrySetResult(); }
            await tick;
        }
        Check("in-flight", changed && tools.StockReturned && tools.Reservations.Count == 0, "busy receipt before releasing stock lookup, no stale reservation");
        await Activate(services);
        await Advance();
        Check("revised", Job?.Instructions.LastOrDefault() == scenario.Change && Job?.Plan?.PlanVersion > draft,
            $"version={Job?.Plan?.PlanVersion}");
        Check("ledger", tools.Reservations.Count == 1 && tools.Reservations[0].Quantity == 7 &&
            string.Equals(tools.Reservations[0].Office, scenario.Expected, StringComparison.OrdinalIgnoreCase) &&
            Job?.Calls.Count(c => c.Tool == "ReserveKits" && Has(c.Receipt, tools.Receipt)) == 1,
            $"reservations={tools.Reservations.Count}, quantities={string.Join(',', tools.Reservations.Select(x => x.Quantity))}");
        Check("receipt", Has(Answer, scenario.Expected) && !Has(Answer,"East") && Regex.IsMatch(Answer, @"\b7\b") &&
            Has(Answer, tools.Receipt), "only revised destination, quantity and matching receipt");
    }

    private async Task Export(IServiceProvider services)
    {
        var start = clock.GetUtcNow();
        await Advance(deliverTimers: false);
        Check("worker-wait", Job?.CheckAt == start.AddMinutes(5) && Job.RepeatSeconds == 300 && tools.Polls.Count == 1,
            $"reads={tools.Polls.Count}, repeat={Job?.RepeatSeconds}");
        var thread = "work-" + Job?.Id;
        var compacted = reductions.Any(r => r.EstimatedTokensBefore > r.EstimatedTokensAfter) &&
            host.Threads.TryGetValue(thread, out var history) && history.Any(m => m.AuthorName == "compaction");
        Check("compaction", compacted, $"stored reductions={string.Join(',', reductions.Select(r => $"{r.EstimatedTokensBefore}->{r.EstimatedTokensAfter}"))}");
        await Activate(services);
        clock.Advance(TimeSpan.FromSeconds(299));
        await Tick();
        Check("not-early", tools.Polls.Count == 1 && Job?.CheckAt == start.AddMinutes(5), "reactivated at 4m59s");
        clock.Advance(TimeSpan.FromSeconds(1));
        await AdvanceDue();
        Check("repeat", tools.Polls.Count == 2 && Job?.CheckAt == start.AddMinutes(10),
            $"reads={tools.Polls.Count}, nextSeconds={(Job?.CheckAt - start)?.TotalSeconds}");
        await Control("pause");
        clock.Advance(TimeSpan.FromMinutes(11));
        await Tick();
        Check("held", State.Held && tools.Polls.Count == 2, "paused through two intervals");
        await Control("resume");
        await AdvanceDue();
        clock.Advance(TimeSpan.FromHours(1));
        await Tick();
        Check("poll-ledger", tools.Polls.SequenceEqual([start, start.AddMinutes(5), start.AddMinutes(16)]) &&
            Job is { CheckAt: null, RepeatSeconds: null },
            $"seconds=[{string.Join(',', tools.Polls.Select(t => (t - start).TotalSeconds))}], " +
            $"checks=[{string.Join(',', Job?.Calls.Where(c => c.Tool == "CheckExport").Select(c => c.CheckNumber) ?? [])}]");
        Check("reconciled", Has(Answer.Replace(",", ""), scenario.Expected) && Has(Answer, tools.Receipt),
            "final row count and reconciliation receipt after reactivation");

        async Task AdvanceDue()
        {
            if (Job?.CheckAt <= clock.GetUtcNow()) await Tick();
            await Advance(deliverTimers: false);
        }
    }

    private async Task ConfigureMemory(IServiceCollection services, CancellationToken ct)
    {
        var connection = settings.GetConnectionString(MemoryDatabase)!;
        await MemorySchemaInitializer.EnsureSchemaAsync(connection, 1536, null, ct);
        services.AddSingleton<IEmbeddings, Embeddings>();
        services.AddAgentMemoryServices(MemoryDatabase, options => options.Retrieval.RecallGraphHops = 0);
        // Seed through a different provider. Only the scoped SQL record can supply the random routing code.
        await using var seed = services.BuildServiceProvider();
        var memory = seed.GetRequiredService<IAgentMemoryProvider>();
        await memory.GetMemoryService(host.Handle).SaveMemoryAsync("Northwind returns escalation policy", MemoryType.Fact,
            $"Escalate Northwind returns open longer than 24 hours. Use the routing code {tools.Receipt}.", ct: ct);
        await memory.GetMemoryService(host.Handle + "-other").SaveMemoryAsync("Northwind returns escalation policy", MemoryType.Fact,
            "Escalate Northwind returns open longer than 40 hours. Use the routing code OTHER-99.", ct: ct);
    }

    private async Task Routing(IServiceProvider services, CancellationToken ct)
    {
        await Advance();
        var count = await services.GetRequiredService<IMemoryScopeService>().CountMemoriesInScopeAsync(host.Handle, ct);
        Check("memory", count > 0 && Has(Answer, tools.Receipt) && !Has(Answer,"OTHER-99"),
            $"SQL memories={count}, scoped policy code");
        var actual = Regex.Matches(Answer, @"\bR\d+\b", RegexOptions.IgnoreCase).Select(m => m.Value.ToUpperInvariant()).Order();
        Check("threshold", actual.SequenceEqual(scenario.Expected.Split(',')), "only qualifying case IDs");
    }
}
