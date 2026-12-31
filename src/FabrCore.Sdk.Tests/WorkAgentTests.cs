using System.Text.Json;
using FabrCore.Core;
using FabrCore.Core.Skills;
using FabrCore.Sdk.Agents;
using FabrCore.Sdk.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FabrCore.Sdk.Tests;

[TestClass]
public class WorkAgentTests
{
    private const string Key = "work-agent.v1";
    private readonly FakeAgentHost host = new("alice:helper");
    private FakeChatClient client = FakeChatClient.WithTextResponse("""{"intent":"new"}""");
    private readonly FakePrincipalStorageProvider storage = new();
    private ServiceProvider services = null!;
    private IFabrCoreAgentProxy agent = null!;
    private WorkState State => host.CustomState[Key].Deserialize<WorkState>()!;

    private sealed class CustomAgent(AgentConfiguration config, IServiceProvider provider, IFabrCoreAgentHost host)
        : FabrCoreWorkAgent(config, provider, host)
    {
        public override Task OnInitialize() => base.OnInitialize();
        public override Task<AgentMessage> OnMessage(AgentMessage message) => base.OnMessage(message);
        public override Task OnEvent(EventMessage message) => base.OnEvent(message);
    }

    private ServiceProvider CreateServices(Microsoft.Extensions.AI.IChatClient? chat = null)
    {
        return new ServiceCollection().AddLogging()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddSingleton<IFabrCoreChatClientService>(new FakeChatClientService(chat ?? client))
            .AddSingleton<IPrincipalScopedFabrCoreStorageProvider>(storage)
            .AddSingleton(new FabrCoreToolRegistry(NullLogger<FabrCoreToolRegistry>.Instance, [typeof(CustomAgent).Assembly]))
            .BuildServiceProvider();
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        if (agent != null) await agent.InternalDisposeAsync();
        if (services != null) await services.DisposeAsync();
    }

    private async Task Activate(WorkState? seed = null, AgentConfiguration? config = null)
    {
        services ??= CreateServices();
        if (agent != null) await agent.InternalDisposeAsync();
        if (seed != null) host.CustomState[Key] = JsonSerializer.SerializeToElement(seed);
        agent = new CustomAgent(config ?? new() { Handle=host.Handle, AgentType="work-agent" }, services, host);
        await agent.InternalInitialize();
    }

    private AgentMessage Send(string text, string owner = "alice", string channel = "chat") =>
        new() { FromHandle = owner, ToHandle = host.Handle, Channel = channel, Message = text };

    private Task<AgentMessage> Tick() => agent.InternalOnMessage(new AgentMessage
    {
        Message = State.Generation, Kind = MessageKind.Response, FromHandle = host.Handle, ToHandle = host.Handle,
        MessageType = "work-agent.tick", Args = new() { ["reminderName"]="work-agent.recover" }
    });

    private static Objective Job(string goal) => new() { Goal=goal, Owner="alice", Channel="chat" };

    [PluginAlias("test-observatory")]
    public sealed class Observatory : FabrCorePlugin
    {
        [System.ComponentModel.Description("Read the cloud cover estimate.")]
        public string ReadCloudCover() => "Clear";

        [System.ComponentModel.Description("Submit an observation notice for the selected telescope.")]
        public async Task<string> SubmitNotice(string telescope)
        {
            await AgentHost.SendMessage(new() { MessageType = "test.notice", Message = telescope });
            return "Notice recorded";
        }
    }

    [TestMethod]
    [DataRow("allow", true, "Clear", true)]
    [DataRow("allow", false, "Clear", false)]
    [DataRow("allow", true, "Fog", false)]
    [DataRow("skip", true, "Clear", false)]
    [DataRow("unknown", true, "Clear", false)]
    public async Task ConditionalDispatchRequiresApprovalAndSourceEvidence(string outcome, bool met,
        string quote, bool expected)
    {
        var job = Job("Submit a notice for T3 only if the sky is clear");
        job.Instructions.Add(job.Goal);
        job.Plan = new() { AllWork = [new() { Id = "notify", Title = job.Goal }] };
        job.Calls.Add(new() { TaskId = "observe", Tool = "ReadCloudCover", Receipt = "\"Clear\"" });
        client = FakeChatClient.Scripted(
            FakeChatClient.ToolCall("notice", "SubmitNotice", """{"telescope":"T3"}"""),
            FakeChatClient.Text(JsonSerializer.Serialize(new
            {
                outcome, reason = "Checked visibility", conditional = true,
                conditions = new[] { new { requirement = "clear sky", met, source = 1, quote } }
            })),
            FakeChatClient.Text(expected ? "Notice recorded" : "No notice sent"),
            FakeChatClient.Text("""{"passed":true,"reason":"reviewed"}"""));
        await Activate(new() { Jobs = [job], Current = job.Id }, new()
        {
            Handle = host.Handle, AgentType = "work-agent", Plugins = ["test-observatory"]
        });
        await Tick();
        Assert.AreEqual(expected ? 1 : 0, host.SentMessages.Count(m => m.MessageType == "test.notice"));
        Assert.AreEqual(expected ? 1 : 0, State.Active!.Calls.Count(c => c.Tool == "SubmitNotice"));
        StringAssert.Contains(client.PromptAt(1), "\"telescope\":\"T3\"");
        Assert.AreEqual(!expected, client.PromptAt(3).Contains("Not executed:"));
    }

    [TestMethod]
    public async Task BusyInstructionDuringActionReviewPreventsDispatch()
    {
        client = FakeChatClient.Scripted(
            FakeChatClient.ToolCall("submit", "SubmitNotice", """{"telescope":"T3"}"""),
            FakeChatClient.Text("""{"outcome":"allow","reason":"requested","conditional":false,"conditions":[]}"""),
            FakeChatClient.Text("Stopped"));
        var intercepted = false;
        services = CreateServices(new ReviewHook(client, async () =>
        {
            intercepted = true;
            await agent.InternalOnMessageBusy(Send("Change the telescope to T8"));
        }));
        var job = Job("Submit T3 observation");
        job.Plan = new() { AllWork = [new() { Id = "notify", Title = job.Goal }] };
        await Activate(new() { Jobs = [job], Current = job.Id }, new()
        {
            Handle = host.Handle, AgentType = "work-agent", Plugins = ["test-observatory"]
        });
        await Tick();
        Assert.IsTrue(intercepted);
        Assert.IsFalse(host.SentMessages.Any(m => m.MessageType == "test.notice"));
        Assert.IsEmpty(State.Active!.Calls);
        Assert.IsNull(State.Active.Final);
    }

    private sealed class ReviewHook(FakeChatClient inner, Func<Task> hook) : Microsoft.Extensions.AI.DelegatingChatClient(inner)
    {
        public override async Task<Microsoft.Extensions.AI.ChatResponse> GetResponseAsync(
            IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, Microsoft.Extensions.AI.ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            if (options?.ResponseFormat is Microsoft.Extensions.AI.ChatResponseFormatJson { SchemaName: "ActionCheck" })
                await hook();
            return await base.GetResponseAsync(messages, options, cancellationToken);
        }
    }

    [TestMethod]
    [DataRow("ReadCloudCover", 0, true)]
    [DataRow("forecaster", 0, true)]
    [DataRow("retired", 0, false)]
    [DataRow("Unassigned", 0, false)]
    [DataRow("ReadCloudCover", 1, false)]
    public async Task CapabilityReopensOnlyAnUnattemptedProducer(string capability, int attempts, bool reopen)
    {
        var job = Job("Report observing conditions");
        job.Instructions.Add(job.Goal);
        job.Plan = new()
        {
            AllWork = [
                new() { Id = "read", Title = "Read cloud cover", Status = "blocked", Attempts = attempts, BlockedReason = "Missing weather" },
                new() { Id = "report", Title = "Report", Status = "blocked", DependencyIds = ["read"], BlockedReason = "Missing weather" }
            ],
            Blockers = [new() { Description = "Missing weather", BlocksWorkItemIds = ["read", "report"] }]
        };
        client = FakeChatClient.WithTextResponse(JsonSerializer.Serialize(new
        {
            resolved = Array.Empty<object>(), retrieve = new[] { new { issueIndex = 0, taskId = "read", capability } }
        }));
        host.HealthResponders["alice:retired"] = () => new()
        {
            Handle = "alice:retired", IsConfigured = false, State = HealthState.Healthy, Timestamp = DateTime.UtcNow
        };
        await Activate(new() { Jobs = [job], Current = job.Id }, new()
        {
            Handle = host.Handle, AgentType = "work-agent", Plugins = ["test-observatory"],
            Args = new() { [HarnessArgs.BackgroundAgents] = "alice:forecaster,alice:retired" }
        });
        await Tick();
        var saved = State.Jobs.Single();
        Assert.AreEqual(reopen ? "pending" : "blocked", saved.TaskById("read")!.Status);
        Assert.AreEqual("blocked", saved.TaskById("report")!.Status);
        Assert.AreEqual("active", saved.Plan!.Blockers.Single().Status);
        Assert.IsEmpty(saved.Calls);
        StringAssert.Contains(client.PromptAt(0), "ReadCloudCover");
        StringAssert.Contains(client.PromptAt(0), "forecaster");
        Assert.IsFalse(client.PromptAt(0).Contains("retired"));
        if (reopen) Assert.AreEqual(capability, saved.RetrievalHints["read"].Single());
        else Assert.IsEmpty(saved.RetrievalHints);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task WorkerUsesOnlyAssignedPluginsAndSkillPins(bool plugin, bool skill)
    {
        const string name = "sky-notes";
        const string version = "1.0.0";
        const string markdown = "---\nname: sky-notes\ndescription: Format sky observations.\n---\nUse UTC.";
        var bytes = System.Text.Encoding.UTF8.GetBytes(markdown);
        var key = FabrCoreSkillStorage.ManifestKey(name, version);
        storage.Seed("alice", FabrCoreSkillStorage.Container, key, new FabrCoreSkillManifest
        {
            Name = name, Version = version, Description = "Format sky observations.", SkillMarkdown = markdown,
            PublishedUtc = DateTimeOffset.UtcNow, TotalUncompressedBytes = bytes.Length,
            DigestSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant()
        });
        var job = Job("Describe the observing conditions");
        job.Plan = new() { AllWork = [new() { Id = "view", Title = job.Goal }] };
        await Activate(new() { Jobs = [job], Current = job.Id }, new()
        {
            Handle = host.Handle, AgentType = "work-agent", Plugins = plugin ? ["test-observatory"] : [],
            Args = skill ? new() { [HarnessArgs.Skills] = name + "@" + version } : []
        });
        await Tick();
        Assert.AreEqual(plugin, client.RequestOptions.First()?.Tools?.Any(t => t.Name == "ReadCloudCover") == true);
        Assert.AreEqual(skill, storage.ReadsFor("alice", FabrCoreSkillStorage.Container, key) > 0);
        Assert.AreEqual(skill, client.PromptAt(0).Contains(name));
    }

    [TestMethod]
    public async Task PlannerSeesBuiltInSchedulingWithoutHostTools()
    {
        client = FakeChatClient.WithTextResponse("""{"intent":"new","workItems":[],"validatedWorkItems":[]}""");
        await Activate();
        await agent.InternalOnMessage(Send("Remind me to check visibility later"));
        await Tick();
        await Tick();
        StringAssert.Contains(client.PromptAt(0), "work_wait_for_check");
        Assert.IsTrue(client.Requests.Skip(1).Any(messages =>
            messages.Any(m => m.Text.Contains("work_wait_for_check"))));
    }

    [TestMethod]
    public async Task RegisteredAndBothHandlersShareDurableInbox()
    {
        var registry = new FabrCoreRegistry(NullLogger<FabrCoreRegistry>.Instance, [typeof(FabrCoreWorkAgent).Assembly]);
        Assert.AreEqual(typeof(FabrCoreWorkAgent), registry.FindAgentType("work-agent"));
        await Activate();
        var request = Send("Review bills");
        await Task.WhenAll(agent.InternalOnMessage(request), agent.InternalOnMessageBusy(request));
        Assert.IsEmpty(State.Jobs);
        await Activate();
        await Tick();
        await agent.InternalOnMessage(request);
        Assert.HasCount(1, State.Jobs);
        Assert.HasCount(1, State.Handled);
        Assert.AreEqual(1, client.CallCount);
    }

    [TestMethod]
    public async Task PauseAfterResumeWinsAndCancellationDoesNotReleaseQueue()
    {
        var a = Job("one");
        await Activate(new() { Current=a.Id, Jobs=[a,Job("two")] });
        await agent.InternalOnMessageBusy(Send("resume"));
        await agent.InternalOnMessage(Send("stop"));
        await Tick();
        await Tick();
        await Activate();
        await agent.InternalOnMessageBusy(Send("cancel"));
        await Tick();
        await Tick();
        Assert.IsTrue(State.Held);
        Assert.IsNull(State.Current);
        Assert.AreEqual("cancelled", State.Jobs[0].Status);
        Assert.AreEqual("queued", State.Jobs[1].Status);
        Assert.AreEqual(0, client.CallCount);
    }

    [TestMethod]
    public async Task UnknownEffectIsBlockedAndIndependentBacklogCanContinue()
    {
        var first = Job("record");
        var second = Job("audit");
        first.Calls.Add(new() { Tool="record", TaskId="one" });
        await Activate(new() { Jobs=[first,second], Current=first.Id });
        await Tick();
        Assert.IsNull(State.Current);
        Assert.AreEqual("waiting", State.Jobs[0].Status);
        Assert.AreEqual(0, client.CallCount);
        Assert.IsTrue(host.SentMessages.Exists(m => m.Channel == "chat" && m.Message!.Contains("record")));
        await Tick();
        Assert.IsGreaterThan(0,client.CallCount);
        Assert.AreEqual("waiting", State.Jobs[0].Status);
    }

    [TestMethod]
    public async Task SnapshotIsScopedPagedAndReadOnly()
    {
        var job = Job("sensitive");
        job.Revision=14;
        job.ListRevision=9;
        job.Plan = new() { AllWork = Enumerable.Range(0,51).Select(i => new WorkItem { Title=i.ToString() }).ToList() };
        await Activate(new() { Jobs=[job], Held=true });
        foreach (var denied in new[] { Send("", "bob"), Send("", channel:"other") })
        {
            denied.MessageType="work.status.get";
            Assert.IsNull((await agent.InternalOnMessageBusy(denied)).Data);
        }
        var request=Send("");
        request.MessageType="work.status.get";
        var first=await agent.InternalOnMessageBusy(request);
        var pages = host.SentMessages.Append(first).Select(m => JsonDocument.Parse(m.Data!).RootElement)
            .OrderBy(j => j.GetProperty("part").GetInt32()).ToList();
        Assert.HasCount(3,pages);
        Assert.IsTrue(pages.All(p => p.GetProperty("listRevision").GetInt32() == 9 && p.GetProperty("held").GetBoolean()));
        Assert.AreEqual(51,pages.Sum(p => p.GetProperty("tasks").GetArrayLength()));
        Assert.AreEqual(14,State.Jobs.Single().Revision);
        Assert.AreEqual(0,client.CallCount);
    }

    [TestMethod]
    public async Task FailedCheckpointLeavesCommandRecoverable()
    {
        await Activate();
        await agent.InternalOnMessageBusy(Send("pause"));
        host.FailStateWrite = true;
        await Tick();
        Assert.IsFalse(State.Held);
        Assert.IsEmpty(host.SentMessages);
        host.FailStateWrite = false;
        await Activate();
        await Tick();
        Assert.IsTrue(State.Held);
        Assert.HasCount(1, State.Handled);
    }

    [TestMethod]
    public async Task ScheduledWorkYieldsAndCanBeCancelledWithoutReleasingPause()
    {
        var job = Job("review");
        await Activate(new() { Jobs=[job,Job("audit")], Current=job.Id });
        await agent.InternalOnMessageBusy(Send("check every 5 minutes until it is done"));
        await Tick();
        Assert.IsNull(State.Current);
        Assert.AreEqual(300,State.Jobs[0].RepeatSeconds);
        Assert.IsNotNull(State.Jobs[0].CheckAt);
        await Activate();
        await agent.InternalOnMessageBusy(Send("stop"));
        await Tick();
        var request = Send("");
        request.MessageType="work.status.get";
        request.Args = new() { ["objectiveId"] = job.Id };
        var snap=await agent.InternalOnMessageBusy(request);
        var json=JsonDocument.Parse(snap.Data!).RootElement;
        Assert.AreEqual(State.Jobs[0].CheckAt, json.GetProperty("nextCheckUtc").GetDateTimeOffset());
        Assert.IsTrue(json.GetProperty("held").GetBoolean());
        var cancel = Send("cancel");
        cancel.Args=request.Args;
        await agent.InternalOnMessage(cancel);
        await Tick();
        Assert.IsNull(State.Jobs[0].CheckAt);
        Assert.IsTrue(State.Held);
        Assert.AreEqual(0,client.CallCount);
    }

    [TestMethod]
    [DataRow("Send the report", "Plan only", false, false)]
    [DataRow("Send the report", null, false, false)]
    [DataRow("Plan only. Prepare the report", "plan only", false, true)]
    [DataRow("Prepare the report", null, true, true)]
    public async Task PlanningHoldRequiresUserEvidence(string request, string? quote, bool flag, bool expected)
    {
        client = FakeChatClient.WithTextResponse(JsonSerializer.Serialize(new
        {
            intent = "new", start = false, planOnly = true, planOnlyQuote = quote
        }));
        await Activate();
        var message = Send(request);
        message.Args = new() { [HarnessMessageArgs.PlanMode] = flag.ToString() };
        await agent.InternalOnMessage(message);
        await Tick();
        Assert.AreEqual(expected, State.Jobs.Single().PlanOnly);
    }

    [TestMethod]
    public async Task RevisedWorkerBriefKeepsQuotedFactsAndLatestInstructionAcrossActivation()
    {
        const string original = "Rank tickets T8 urgent and T9 routine.";
        const string revision = "Return urgent tickets only.";
        client = FakeChatClient.Scripted(
            FakeChatClient.Text("""
                {"intent":"new","suppliedItems":[{"id":"T8","fact":"T8 urgent"},{"id":"T9","fact":"T9 routine"},
                {"id":"T8","fact":"T8 deferred"},{"id":"T7","fact":"T9 routine"}]}
                """),
            FakeChatClient.Text("""{"intent":"edit","change":"Review tickets"}"""),
            FakeChatClient.Text("T8"),
            FakeChatClient.Text("""{"passed":true,"reason":"Checked"}"""));
        await Activate();
        await agent.InternalOnMessage(Send(original));
        await Tick();
        await agent.InternalOnMessageBusy(Send(revision));
        await Tick();
        var saved = State;
        var job = saved.Jobs.Single();
        Assert.HasCount(2, job.SuppliedItems);
        CollectionAssert.AreEqual(new[] { original, revision }, job.Instructions);
        job.Goal = job.PendingEdit!;
        job.PendingEdit = null;
        job.Plan = new() { AllWork = [new() { Id = "filter", Title = "Filter tickets" }] };
        saved.Current = job.Id;
        await Activate(saved);
        await Tick();
        foreach (var messages in client.Requests.Skip(2))
        {
            Assert.IsTrue(messages.Any(m => m.Text.Contains("\"fact\":\"T8 urgent\"") &&
                m.Text.Contains("\"latestInstruction\":\"" + revision + "\"")));
        }
        Assert.AreEqual("completed", State.Active!.Plan!.AllWork.Single().Status);
    }

    [TestMethod]
    [DataRow(false, 2)]
    [DataRow(true, 1)]
    public async Task EmptyDraftRetriesOnceUnlessBlocked(bool blocked, int expectedAttempts)
    {
        client = FakeChatClient.WithTextResponse(blocked
            ? """{"blockers":[{"id":"b","description":"Which department?"}]}"""
            : "{}");
        var job = Job("Prepare a staffing report");
        await Activate(new() { Jobs = [job] });
        await Tick();
        Assert.AreEqual(expectedAttempts, client.RequestOptions.Count(o =>
            o?.ResponseFormat is Microsoft.Extensions.AI.ChatResponseFormatJson
                { SchemaName: "WorkItemsAndBlockersResponse" }));
        var result = State.Jobs.Single();
        Assert.AreEqual("waiting", result.Status);
        Assert.IsEmpty(result.Calls);
        if (blocked) Assert.AreEqual("Which department?", result.Question);
    }

    [TestMethod]
    public async Task RepeatingPausedEditKeepsUnstartedDraft()
    {
        client = FakeChatClient.WithTextResponse("""{"intent":"new"}""");
        var job = Job("Only overdue invoices");
        job.Instructions = ["Check invoices", "Only overdue invoices"];
        job.Plan = new() { AllWork = [new() { Id = "check", Title = "List overdue invoices", Status = "pending" }] };
        job.ListRevision = 2;
        await Activate(new() { Jobs = [job], Current = job.Id, Held = true });
        await Activate();
        await agent.InternalOnMessageBusy(Send(job.Instructions[^1]));
        await Tick();
        await Tick();
        Assert.IsTrue(State.Held);
        Assert.AreEqual(job.Goal, State.Active!.Goal);
        Assert.IsNull(State.Active.PendingEdit);
        Assert.AreEqual(0, client.CallCount);
        Assert.AreEqual(2, State.Jobs.Single().ListRevision);
        await agent.InternalOnMessageBusy(Send("cancel"));
        await Tick();
        var message = host.SentMessages.Single(m => m.MessageType == "_status");
        Assert.AreEqual(job.Channel, message.Channel);
        var data = JsonSerializer.Deserialize<JsonElement>(message.Data!);
        Assert.AreEqual(job.Id, data.GetProperty("objectiveId").GetString());
        Assert.AreEqual(3, data.GetProperty("listRevision").GetInt32());
    }

    [TestMethod]
    public async Task RepeatedInstructionCanAnswerAnOpenQuestionWhilePaused()
    {
        client = FakeChatClient.WithTextResponse("""{"intent":"answer","change":"Keep only urgent items"}""");
        var job = Job("Only urgent items");
        job.Instructions = ["Review the queue", job.Goal];
        job.Question = "Which items should I include?";
        job.Plan = new() { AllWork = [new() { Id = "check", Title = "Review", Status = "blocked" }] };
        await Activate(new() { Jobs = [job], Current = job.Id, Held = true });
        await agent.InternalOnMessageBusy(Send(job.Goal));
        await Tick();
        Assert.IsTrue(State.Held);
        Assert.AreEqual("Keep only urgent items", State.Jobs.Single().PendingEdit);
        Assert.IsNull(State.Active!.Question);
    }

    [TestMethod]
    public async Task InFlightRevisionRebuildsUnfinishedActionsWithExistingReceipts()
    {
        client = FakeChatClient.WithTextResponse("""
            {"workItems":[{"id":"send","title":"Send revised parcel"}],
             "validatedWorkItems":[{"id":"send","title":"Send revised parcel"}]}
            """);
        var job = Job("Send a parcel to Seattle");
        job.Instructions = [job.Goal, "Use Portland instead"];
        job.PendingEdit = "Send a parcel to Portland";
        job.Calls.Add(new() { TaskId = "weigh", Tool = "WeighParcel", Receipt = "Weight 6 kg" });
        job.Plan = new()
        {
            PlanVersion = 4,
            AllWork = [
                new() { Id = "weigh", Title = "Weigh parcel", Status = "in_progress", Attempts = 1 },
                new() { Id = "send", Title = "Ship to Seattle", Status = "pending" }
            ]
        };
        await Activate(new() { Jobs = [job], Current = job.Id });
        await Tick();
        Assert.IsTrue(client.RequestOptions.Any(o => o?.ResponseFormat is
            Microsoft.Extensions.AI.ChatResponseFormatJson { SchemaName: "WorkItemsAndBlockersResponse" }));
        Assert.IsTrue(client.Requests.First().Any(m => m.Text.Contains("Weight 6 kg") && m.Text.Contains("Portland")));
        Assert.AreEqual(5, State.Active!.Plan!.PlanVersion);
        Assert.AreEqual("Send revised parcel", State.Active.Plan.AllWork.Single().Title);
        Assert.AreEqual("Weight 6 kg", State.Active.Calls.Single().Receipt);
    }

    [TestMethod]
    public async Task ReviewCanVerifyReceiptFromBeforeReplan()
    {
        client = FakeChatClient.Scripted(FakeChatClient.Text("Booked with reference B74"),
            FakeChatClient.Text("""{"passed":true,"reason":"verified"}"""));
        var job = Job("Confirm booking");
        job.Calls.Add(new() { TaskId = "previous", Tool = "Book", Receipt = "B74" });
        job.Plan = new() { AllWork = [new() { Id = "current", Title = "Confirm booking" }] };
        await Activate(new() { Jobs = [job], Current = job.Id });
        await Tick();
        Assert.IsTrue(client.Requests.Last().Any(m => m.Text.Contains("\"taskId\":\"previous\"") &&
            m.Text.Contains("\"receipt\":\"B74\"")));
        Assert.HasCount(1, State.Active!.Calls);
    }

    [TestMethod]
    public async Task PlannedTaskStartsInExecutionModeWithoutSyntheticModeChange()
    {
        var job = Job("Review the supplied records");
        job.Plan = new() { AllWork = [new() { Id = "review", Title = "Review records" }] };
        await Activate(new() { Jobs = [job], Current = job.Id });
        await Tick();

        var instructions = client.RequestOptions.First()?.Instructions;
        StringAssert.Contains(instructions!, "currently operating in the execute mode");
        Assert.IsFalse(client.Requests.First().Any(m => m.Text.StartsWith("[Mode changed:", StringComparison.Ordinal)),
            "The framework's mode transition appears as a user instruction and can trigger Azure Prompt Shields.");
    }

    [TestMethod]
    [DataRow("SUP-431", true)]
    [DataRow("unsupported receipt", false)]
    public async Task PlannedBlockerRequiresEvidenceBeforeReopening(string quote, bool supported)
    {
        client = FakeChatClient.WithTextResponse(JsonSerializer.Serialize(new
        {
            resolved = new[] { new { issueIndex = 0, factIndex = 1, evidence = quote } }
        }));
        var job = Job("Return the recorded receipt");
        job.Plan = new()
        {
            AllWork = [
                new() { Id = "record", Title = "Record review", Status = "completed", Result = "Recorded" },
                new() { Id = "report", Title = "Report receipt", Status = "blocked", BlockedReason = "Need receipt", DependencyIds = ["record"] }
            ],
            Blockers = [new() { Description = "Need receipt", BlocksWorkItemIds = ["report"] }]
        };
        job.Calls.Add(new() { TaskId = "record", Tool = "RecordReview", Receipt = "SUP-431" });
        await Activate(new() { Jobs = [job], Current = job.Id });
        await Tick();

        var saved = State.Jobs.Single();
        Assert.AreEqual(supported ? "pending" : "blocked", saved.TaskById("report")!.Status);
        Assert.AreEqual(supported ? "resolved" : "active", saved.Plan!.Blockers.Single().Status);
        Assert.AreEqual(supported ? "running" : "waiting", saved.Status);
        Assert.AreEqual(1, client.CallCount);
        Assert.HasCount(1, saved.Calls);
    }

    [TestMethod]
    public async Task MissingInputIsRecheckedOnlyOnceAndTheWorkerGetsTheSourceFact()
    {
        client = FakeChatClient.Scripted(
            FakeChatClient.Text("BLOCKED: Which account?"),
            FakeChatClient.Text("""{"resolved":[{"issueIndex":0,"factIndex":0,"evidence":"Account A"}]}"""),
            FakeChatClient.Text("BLOCKED: Which account?"));
        var job = Job("Review records");
        job.Instructions.Add("Review Account A");
        job.Plan = new() { AllWork = [new() { Id = "check", Title = "Check account" }] };
        await Activate(new() { Jobs = [job], Current = job.Id });
        await Tick();
        await Tick();
        await Tick();
        await Tick();

        Assert.AreEqual(3, client.CallCount);
        Assert.IsTrue(client.Requests.Last().Any(m => m.Text.Contains("\"supportingFact\":\"Account A\"")));
        Assert.AreEqual("waiting", State.Jobs.Single().Status);
        Assert.AreEqual("Which account?", State.Jobs.Single().Question);
    }

    [TestMethod]
    [DataRow("Rendering", 2, false, true)]
    [DataRow("Rendering", 2, true, true)]
    [DataRow("Rendering", 1, false, false)]
    [DataRow("Queued", 2, false, false)]
    public async Task PendingReviewNeedsEvidenceFromCurrentCheck(string quote, int check, bool passed, bool scheduled)
    {
        var job = Job("Check the render every minute until complete");
        job.RepeatSeconds = 60;
        job.CheckReason = "Waiting for render";
        job.CheckNumber = 2;
        job.CheckTool = "ReadRender";
        job.Plan = new() { AllWork = [new() { Id = "watch", Title = job.Goal, Status = "in_progress" }] };
        var started = DateTimeOffset.UtcNow.AddSeconds(-12);
        job.Calls.Add(new() { TaskId = "watch", Tool = "ReadRender", CheckNumber = check,
            Receipt = "Rendering 50%", StartedAt = started });
        client = FakeChatClient.Scripted(FakeChatClient.Text("Render at 50%"),
            FakeChatClient.Text(JsonSerializer.Serialize(new { passed, reason = "In progress" })),
            FakeChatClient.Text(JsonSerializer.Serialize(new { running = true, quote })));
        await Activate(new() { Current = job.Id, Jobs = [job] });
        await Tick();
        var saved = State.Jobs.Single();
        Assert.AreEqual(scheduled, saved.CheckAt != null);
        if (scheduled) Assert.AreEqual(started.AddSeconds(60), saved.CheckAt);
        Assert.AreEqual(scheduled, saved.Status == "scheduled");
        Assert.AreEqual(!scheduled, saved.Correction != null);
        Assert.IsNull(saved.Final);
    }

    [TestMethod]
    [DataRow(true, 10)]
    [DataRow(false, 120)]
    public async Task NewUserWaitAndOverrunBothStartAFreshInterval(bool userWait, int ageSeconds)
    {
        var job = Job("Watch the render");
        job.Focus = "watch";
        job.CheckTool = "ReadRender";
        job.CheckReason = job.Goal;
        job.RepeatSeconds = 60;
        job.Plan = new() { AllWork = [new() { Id = "watch", Title = job.Goal, Status = "in_progress" }] };
        job.Calls.Add(new() { TaskId = "watch", Tool = "ReadRender", Receipt = "Rendering",
            StartedAt = DateTimeOffset.UtcNow.AddSeconds(-ageSeconds) });
        client = FakeChatClient.WithTextResponse("PENDING: Rendering");
        await Activate(new() { Jobs = [job], Current = job.Id });
        if (userWait) await agent.InternalOnMessageBusy(Send("Check every 1 minute"));
        var earliest = DateTimeOffset.UtcNow.AddMinutes(1);
        await Tick();
        var saved = State.Jobs.Single();
        Assert.AreEqual("scheduled", saved.Status);
        Assert.IsTrue(saved.CheckAt >= earliest && saved.CheckAt <= DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.AreEqual(60, saved.RepeatSeconds);
    }

    [TestMethod]
    public async Task UnnamedRecurringReadReusesReceiptAcrossTasksAndActivationButRefreshesWhenDue()
    {
        var job = Job("Check cloud cover every minute");
        job.RepeatSeconds = 60;
        job.Plan = new() { AllWork = [
            new() { Id = "observe", Title = "Observe sky" },
            new() { Id = "compare", Title = "Compare sky conditions", DependencyIds = ["observe"] }
        ] };
        var config = new AgentConfiguration
        {
            Handle = host.Handle, AgentType = "work-agent", Plugins = ["test-observatory"],
            Args = new() { ["_WorkAgentRepeatSafeTools"] = "ReadCloudCover" }
        };
        var allow = """{"outcome":"allow","reason":"Read","conditional":false}""";
        var passed = """{"passed":true,"reason":"Observed"}""";
        client = FakeChatClient.Scripted(
            FakeChatClient.ToolCall("one", "ReadCloudCover", "{}"), FakeChatClient.Text(allow),
            FakeChatClient.Text("Clear"), FakeChatClient.Text(passed),
            FakeChatClient.ToolCall("duplicate", "ReadCloudCover", "{}"),
            FakeChatClient.ToolCall("wait", "work_wait_for_check",
                """{"delaySeconds":3,"repeat":true,"reason":"Observe again","readOnlyStatusTool":null}"""),
            FakeChatClient.Text("Waiting"),
            FakeChatClient.ToolCall("two", "ReadCloudCover", "{}"), FakeChatClient.Text(allow),
            FakeChatClient.Text("Clear"), FakeChatClient.Text(passed),
            FakeChatClient.Text("""{"running":false,"quote":null}"""));
        await Activate(new() { Current = job.Id, Jobs = [job] }, config);
        await Tick();
        await Activate(config: config);
        await Tick();
        var copy = State;
        var scheduled = copy.Jobs.Single();
        Assert.AreEqual("scheduled", scheduled.Status);
        Assert.AreEqual(scheduled.Calls.Single().StartedAt!.Value.AddSeconds(60), scheduled.CheckAt);
        scheduled.CheckAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        await Activate(copy, config);
        await Tick();
        CollectionAssert.AreEqual(new[] { 0, 1 }, State.Jobs.Single().Calls.Select(c => c.CheckNumber).ToArray());
    }

    [TestMethod]
    public async Task DueCheckRunsAtNextBoundaryAndRespectsDependencies()
    {
        var first = Job("full inventory");
        var due = Job("pending review");
        due.Status = "scheduled";
        due.CheckAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        due.Plan = new()
        {
            AllWork = [
                new() { Id = "finish", Title = "Report", DependencyIds = ["read"] },
                new() { Id = "read", Title = "Look up status" }
            ]
        };
        await Activate(new() { Jobs = [first, due], Current = first.Id });
        await Tick();
        var state = State;
        Assert.AreEqual(due.Id, state.Current);
        Assert.AreEqual(1, state.Active!.CheckNumber);
        Assert.AreEqual(0, state.Active.TaskById("finish")!.Attempts);
        Assert.AreEqual(1, state.Active.TaskById("read")!.Attempts);
        Assert.AreEqual("queued", state.Jobs.First(j => j.Id == first.Id).Status);
    }

    [TestMethod]
    public async Task OldGenerationWakeCannotRunCurrentWork()
    {
        await Activate(new() { Jobs = [Job("current")] });
        await agent.InternalOnMessage(new AgentMessage
        {
            Message = "old", Kind = MessageKind.Response, FromHandle = host.Handle, ToHandle = host.Handle,
            MessageType = "work-agent.tick", Args = new() { ["reminderName"]="work-agent.next" }
        });
        Assert.AreEqual(0, client.CallCount);
        Assert.IsNull(State.Current);
    }

    [TestMethod]
    public async Task ResetDiscardsPendingMessages()
    {
        await Activate();
        await agent.InternalOnMessageBusy(Send("old"));
        await agent.InternalReset();
        host.CustomState.Clear();
        await Activate();
        await Tick();
        Assert.IsEmpty(State.Jobs);
        Assert.AreEqual(0,client.CallCount);
    }

    [TestMethod]
    public async Task UnsupportedCheckpointIsPreserved()
    {
        host.CustomState[Key]=JsonSerializer.SerializeToElement(new { Version=42 });
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Activate());
        Assert.AreEqual(42,host.CustomState[Key].GetProperty("Version").GetInt32());
    }
}
