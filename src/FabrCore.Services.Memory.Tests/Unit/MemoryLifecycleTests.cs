using System.Text.Json;
using FabrCore.Core;
using FabrCore.Sdk;
using FabrCore.Services.Memory.Abstractions;
using FabrCore.Services.Memory.Configuration;
using FabrCore.Services.Memory.Models;
using FabrCore.Services.Memory.Services;
using FabrCore.Services.Memory.Tests.Infrastructure;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace FabrCore.Services.Memory.Tests.Unit;

[TestClass]
public sealed class MemoryLifecycleTests
{
    [TestMethod]
    public void RecallDirectoryBoundsAndQuotesTopicsAndPrioritizesInstructions()
    {
        var id = Guid.NewGuid();
        var entry = new MemoryIndexEntry { MemoryId = id, Type = MemoryType.Instruction,
            Title = "Mira\n- memory:fake", DescriptionHook = "private body" };
        var index = new MemoryIndex { Entries = [new() { MemoryId = Guid.NewGuid(), Title = "fact" }, entry, entry] };
        Assert.IsNull(MemoryAwareCompactionService.BuildRecallMarkers(index, [], 12));
        var data = MemoryAwareCompactionService.BuildRecallMarkers(index, [], 400)!;
        Assert.AreEqual("user", data.Role);
        Assert.AreEqual("agent-memory", data.AuthorName);
        Assert.IsTrue(CompactionService.EstimateTokens(data) <= 400);
        var text = JsonSerializer.Deserialize<List<AIContent>>(data.ContentsJson!, AgentAbstractionsJsonUtilities.DefaultOptions)!
            .OfType<TextContent>().Single().Text;
        Assert.Contains("RecallMemories", text);
        Assert.DoesNotContain("private body", text);
        var lines = text.Split('\n').Where(l => l.StartsWith("- memory:")).ToList();
        Assert.HasCount(2, lines);
        Assert.Contains($"memory:{id:N} [Instruction]", lines[0]);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RebuildsOnlyCurrentScopedMarkersWhenMemoryReinjectionIsEnabled(bool enabled)
    {
        var (host, history) = History(3500);
        var original = (await host.GetThreadMessagesAsync("thread")).ToList();
        original[0].ContentsJson = JsonSerializer.Serialize<List<AIContent>>([new TextContent("retired pointer")],
            AgentAbstractionsJsonUtilities.DefaultOptions);
        var memory = Substitute.For<IAgentMemoryService>();
        memory.ExtractMemoriesAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<MemoryEntry>());
        var id = Guid.NewGuid();
        memory.GetMemoryIndexAsync(Arg.Any<CancellationToken>()).Returns(new MemoryIndex {
            Entries = [new() { MemoryId = id, Title = "current topic" }] });
        var chat = FakeChatClient.WithText("active handover");
        var service = new MemoryAwareCompactionService(NullLoggerFactory.Instance, new TestChatClientService(chat));
        var options = new AgentMemoryOptions();
        options.HotIndex.ReInjectAfterCompaction = enabled;
        var result = await service.CompactAsync(history, new CompactionConfig {
            Enabled = true, MaxContextTokens = 4000, Threshold = .5, KeepLastN = 1 }, memory, options, "default");
        Assert.IsTrue(result.WasCompacted);
        Assert.IsFalse(chat.ReceivedMessages.SelectMany(m => m).Any(m => m.Text.Contains("retired pointer")));
        await host.Received(1).ReplaceThreadMessagesAsync("thread", Arg.Is<IEnumerable<StoredChatMessage>>(messages =>
            messages.Count(m => m.AuthorName == "agent-memory") == (enabled ? 1 : 0) &&
            messages.Any(m => m.ContentsJson!.Contains(id.ToString("N"))) == enabled &&
            messages.Last().ContentsJson == original.Last().ContentsJson));
        await memory.Received(enabled ? 1 : 0).GetMemoryIndexAsync(Arg.Any<CancellationToken>());
        Assert.IsNull(new FabrCoreHarnessOptions().HistoryCompaction);
    }

    [TestMethod]
    public void DuplicateMemoryToolsFailBeforeChangingHarnessConfiguration()
    {
        var memory = Substitute.For<IAgentMemoryService>();
        memory.ScopeKey.Returns("core");
        var options = new FabrCoreHarnessOptions().WithMemory(memory, includeTools: true);
        var providers = options.AIContextProviders;
        Assert.Throws<ArgumentException>(() => options.WithMemory(memory, includeTools: true));
        Assert.AreSame(providers, options.AIContextProviders);
        Assert.HasCount(8, options.ChatOptions!.Tools!);
    }

    [TestMethod]
    public async Task HarnessMemoryCompactionPropagatesFailuresAndPreservesHistory()
    {
        var (host, history) = History();
        var memory = Substitute.For<IAgentMemoryService>();
        memory.ExtractMemoriesAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<CancellationToken>())
            .Returns<Task<IReadOnlyList<MemoryEntry>>>(_ => throw new InvalidOperationException("storage unavailable"));
        var service = new MemoryAwareCompactionService(NullLoggerFactory.Instance, new TestChatClientService(FakeChatClient.WithText("summary")));
        var handler = new MemoryCompactionHandler(memory, service, new(), NullLoggerFactory.Instance);
        var options = new FabrCoreHarnessOptions().WithMemory(memory).WithMemoryCompaction(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() => options.HistoryCompaction!(history, Config()));
        await host.DidNotReceive().ReplaceThreadMessagesAsync(Arg.Any<string>(), Arg.Any<IEnumerable<StoredChatMessage>>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.ExtractMemoriesAsync(
            new List<ChatMessage> { new(ChatRole.User, "remember this") }, keepLastN: 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => handler.ExtractMemoriesAsync(new List<ChatMessage>(), -1));
    }

    [TestMethod]
    public async Task MemoryToolsAreScopedAndPassCancellationWithoutExposingItToTheModel()
    {
        var memory = Substitute.For<IAgentMemoryService>();
        memory.ScopeKey.Returns("own");
        var tools = MemoryHarnessExtensions.CreateMemoryTools(memory);
        var risks = MemoryHarnessExtensions.GetMemoryToolRisks(tools);
        var save = tools.Cast<AIFunction>().Single(t => t.Name == "SaveMemory");
        Assert.AreEqual(InternalAgentToolRisk.MemoryWrite, risks[save.Name]);
        Assert.AreEqual("own", ((IScopedAgentMemoryTool)save).WriteScope);
        Assert.DoesNotContain("ct", save.JsonSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name));
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await save.InvokeAsync(new AIFunctionArguments {
            ["title"] = "note", ["type"] = "Fact", ["content"] = "content"
        }, cancel.Token));
        await memory.DidNotReceiveWithAnyArgs().SaveMemoryAsync(default!, default, default!);
        Assert.Throws<ArgumentException>(() => MemoryHarnessExtensions.GetMemoryToolRisks([AIFunctionFactory.Create(() => "not memory")]));
    }

    [TestMethod]
    public async Task LayeredMemoryReadsBothButMutatesOnlyOwn()
    {
        var provider = Substitute.For<IAgentMemoryProvider>();
        var core = Substitute.For<IAgentMemoryService>();
        var own = Substitute.For<IAgentMemoryService>();
        provider.GetMemoryService("core").Returns(core);
        provider.GetMemoryService("internal:4:core:research").Returns(own);
        var c = new MemoryEntry { Id = Guid.NewGuid(), ScopeKey = "core", Content = "core" };
        var o = new MemoryEntry { Id = Guid.NewGuid(), ScopeKey = "internal:4:core:research", Content = "own" };
        core.RecallAsync("q", null, default).Returns(new MemoryRecallResult { WarmMemories = [c] });
        own.RecallAsync("q", null, default).Returns(new MemoryRecallResult { WarmMemories = [o] });
        var memory = provider.ForInternalAgent("core", "research", InternalAgentMemoryMode.CoreAndOwn);
        var recall = await memory.RecallAsync("q");
        CollectionAssert.AreEqual(new[] { o.Id, c.Id }, recall.WarmMemories.Select(e => e.Id).ToArray());
        await memory.ForgetMemoryAsync(c.Id);
        await own.Received(1).ForgetMemoryAsync(c.Id);
        await core.DidNotReceive().ForgetMemoryAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        Assert.AreSame(core, provider.ForInternalAgent("core", "research", InternalAgentMemoryMode.CoreOnly));
        Assert.AreSame(own, provider.ForInternalAgent("core", "research", InternalAgentMemoryMode.OwnOnly));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task HarnessPreservesPointersOnlyForIndexPlansWithoutMutatingRecall(bool indexOnly)
    {
        var memory = Substitute.For<IAgentMemoryService>();
        var recall = new MemoryRecallResult
        {
            Plan = indexOnly ? RetrievalPlan.HotIndexOnly() : RetrievalPlan.Standard(),
            HotIndex = new MemoryIndex { Entries = [new() { Title = "pointer" }] }
        };
        memory.RecallAsync(Arg.Any<string>(), null, Arg.Any<CancellationToken>()).Returns(recall);
        memory.FormatRecallContext(Arg.Any<MemoryRecallResult>()).Returns(c =>
            string.Join(",", c.Arg<MemoryRecallResult>().HotIndex.Entries.Select(e => e.Title)));
        var client = FakeChatClient.WithText("done");
        var options = new FabrCoreHarnessOptions { DisableTodoProvider = true, DisableAgentModeProvider = true, DisableOpenTelemetry = true };
        var harness = new FabrCoreHarnessAgent(client, options.WithMemory(memory));
        await harness.RunAsync("question", await harness.CreateSessionAsync());
        Assert.AreEqual(indexOnly, client.ReceivedMessages.Single().Any(m => m.AuthorName == "agent-memory" && m.Text == "pointer"));
        Assert.AreEqual("pointer", recall.HotIndex.Entries.Single().Title);
    }

    [TestMethod]
    public async Task HarnessRecallsFreshBoundedContextAcrossInvocations()
    {
        var memory = Substitute.For<IAgentMemoryService>();
        memory.RecallAsync(Arg.Any<string>(), null, Arg.Any<CancellationToken>()).Returns(new MemoryRecallResult());
        memory.FormatRecallContext(Arg.Any<MemoryRecallResult>()).Returns(AgentMemoryService.MemoryContextStart + new string('x', 3000) + AgentMemoryService.MemoryContextEnd);
        var client = FakeChatClient.WithText("done");
        var options = new FabrCoreHarnessOptions { DisableTodoProvider = true, DisableAgentModeProvider = true, DisableOpenTelemetry = true };
        options.WithMemory(memory, maxContextCharacters: 512);
        var harness = new FabrCoreHarnessAgent(client, options);
        var session = await harness.CreateSessionAsync();
        await harness.RunAsync("first question", session);
        await harness.RunAsync("second question", session);
        await memory.Received(1).RecallAsync("first question", null, Arg.Any<CancellationToken>());
        await memory.Received(1).RecallAsync("second question", null, Arg.Any<CancellationToken>());
        var injected = client.ReceivedMessages.Last().Where(m => m.AuthorName == "agent-memory").Last();
        Assert.IsLessThanOrEqualTo(512, injected.Text.Length);
        Assert.EndsWith(AgentMemoryService.MemoryContextEnd, injected.Text);
    }

    [TestMethod]
    public async Task CompactionExtractionFailurePreservesHistory()
    {
        var (host, history) = History();
        var memory = Substitute.For<IAgentMemoryService>();
        memory.ExtractMemoriesAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<CancellationToken>())
            .Returns<Task<IReadOnlyList<MemoryEntry>>>(_ => throw new InvalidOperationException("write failed"));
        var service = new MemoryAwareCompactionService(NullLoggerFactory.Instance, new TestChatClientService(FakeChatClient.WithText("summary")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CompactAsync(history, Config(), memory, new(), "default"));
        await host.DidNotReceive().ReplaceThreadMessagesAsync(Arg.Any<string>(), Arg.Any<IEnumerable<StoredChatMessage>>());
    }

    [TestMethod]
    public void RepeatedMessagesFoldOnlyConsecutivePlainTextFromSameAuthor()
    {
        static StoredChatMessage Message(string text, string author = "sender", string role = "user") => new()
        {
            Role = role, AuthorName = author,
            ContentsJson = JsonSerializer.Serialize<List<AIContent>>([new TextContent(text)], AgentAbstractionsJsonUtilities.DefaultOptions)
        };
        var status = Message("waiting");
        var other = Message("waiting", "reviewer");
        var correction = Message("still pending");
        var tool = Message("tool data", "call", "tool");
        var result = MemoryAwareCompactionService.FoldRepeatedText(
            [status, status, status, other, correction, status, status, tool, tool, tool]);
        Assert.HasCount(8, result);
        Assert.Contains("3 times", result[0].ContentsJson!);
        Assert.Contains("waiting", result[0].ContentsJson!);
        Assert.DoesNotContain("3 times", status.ContentsJson!);
        Assert.AreSame(other, result[1]);
        Assert.AreSame(correction, result[2]);
        Assert.AreSame(status, result[3]);
        Assert.HasCount(3, result.Where(m => m == tool).ToList());
    }

    [TestMethod]
    public async Task HandoverStyleSamplesLongHistoryButChatStillSeesEveryDetail()
    {
        var (_, history) = History(32_000);
        var memory = Substitute.For<IAgentMemoryService>();
        memory.ExtractMemoriesAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<MemoryEntry>());
        memory.GetMemoryIndexAsync(Arg.Any<CancellationToken>()).Returns(new MemoryIndex());
        var decision = new FakeDecision("""{"routine":{"noul":0.99}}""");
        var chat = FakeChatClient.WithText("continuation");
        var service = new MemoryAwareCompactionService(NullLoggerFactory.Instance,
            new TestChatClientService(chat) { Decision = decision });
        // Keep two real 32K turns in the summary input. The stale memory directory is excluded.
        Assert.IsTrue((await service.CompactAsync(history, Config(1), memory, new(), "default")).WasCompacted);
        Assert.IsTrue(decision.Requests.Single().State.ToJsonString().Length < 4_000);
        StringAssert.Contains(chat.ReceivedMessages.Single().First().Text, "one short line");
        Assert.IsTrue(chat.ReceivedMessages.Single().Last().Text.Length > 64_000);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CompactionForcedSplitExcludesInjectedEvidence(bool graph)
    {
        var (host, history) = History(graph: graph);
        var memory = Substitute.For<IAgentMemoryService>();
        memory.ExtractMemoriesAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<MemoryEntry>());
        memory.GetMemoryIndexAsync(Arg.Any<CancellationToken>()).Returns(new MemoryIndex());
        var config = Config(100);
        var chat = FakeChatClient.WithText("continuation");
        var service = new MemoryAwareCompactionService(NullLoggerFactory.Instance, new TestChatClientService(chat));
        var result = await service.CompactAsync(history, config, memory, new(), "default");
        Assert.IsFalse(chat.ReceivedMessages.SelectMany(messages => messages).Any(m => m.Text.Contains("graph-only evidence")));
        Assert.IsTrue(result.WasCompacted);
        await memory.Received(1).ExtractMemoriesAsync(Arg.Is<IList<ChatMessage>>(m => m.Count == 1 && m[0].Text.Contains("source")), Arg.Any<CancellationToken>());
        await host.Received(1).ReplaceThreadMessagesAsync("thread", Arg.Any<IEnumerable<StoredChatMessage>>());
    }

    [TestMethod]
    public async Task CompactionMissingSummaryClientPreservesHistory()
    {
        var (host, history) = History();
        var memory = Substitute.For<IAgentMemoryService>();
        memory.ExtractMemoriesAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<MemoryEntry>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => new MemoryAwareCompactionService(NullLoggerFactory.Instance)
            .CompactAsync(history, Config(), memory, new(), "default"));
        await host.DidNotReceive().ReplaceThreadMessagesAsync(Arg.Any<string>(), Arg.Any<IEnumerable<StoredChatMessage>>());
    }

    [TestMethod]
    public async Task CompactionRejectsSummaryThatExpandsHistory()
    {
        var (host, history) = History();
        var memory = Substitute.For<IAgentMemoryService>();
        memory.ExtractMemoriesAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<MemoryEntry>());
        memory.GetMemoryIndexAsync(Arg.Any<CancellationToken>()).Returns(new MemoryIndex());
        var service = new MemoryAwareCompactionService(NullLoggerFactory.Instance,
            new TestChatClientService(FakeChatClient.WithText(new string('x', 20000))));
        var result = await service.CompactAsync(history, Config(), memory, new(), "default");
        Assert.IsFalse(result.WasCompacted);
        await host.DidNotReceive().ReplaceThreadMessagesAsync(Arg.Any<string>(), Arg.Any<IEnumerable<StoredChatMessage>>());
    }

    [TestMethod]
    public async Task CompactionHandlerPropagatesCancellation()
    {
        var (host, history) = History();
        var memory = Substitute.For<IAgentMemoryService>();
        memory.ExtractMemoriesAsync(Arg.Any<IList<ChatMessage>>(), Arg.Any<CancellationToken>())
            .Returns<Task<IReadOnlyList<MemoryEntry>>>(_ => throw new OperationCanceledException());
        var handler = new MemoryCompactionHandler(memory, new MemoryAwareCompactionService(NullLoggerFactory.Instance), new(), NullLoggerFactory.Instance);
        await Assert.ThrowsAsync<OperationCanceledException>(() => handler.CompactAsync(history, Config()));
        await host.DidNotReceive().ReplaceThreadMessagesAsync(Arg.Any<string>(), Arg.Any<IEnumerable<StoredChatMessage>>());
    }

    private static CompactionConfig Config(int keepLastN = 2) => new() { Enabled = true, MaxContextTokens = 100, Threshold = 0.5, KeepLastN = keepLastN };
    private static (IFabrCoreAgentHost Host, FabrCoreChatHistoryProvider History) History(int length = 1000, bool graph = false)
    {
        var host = Substitute.For<IFabrCoreAgentHost>();
        var messages = Enumerable.Range(0, 4).Select(i => new StoredChatMessage {
            Role = i == 0 && !graph ? "system" : "user", AuthorName = i == 0 ? (graph ? "agent-graphrag" : "agent-memory") : null,
            ContentsJson = JsonSerializer.Serialize<List<AIContent>>([new TextContent(i == 0 && graph ? "graph-only evidence" : "source " + new string('x', length))], AgentAbstractionsJsonUtilities.DefaultOptions)
        }).ToList();
        host.GetThreadMessagesAsync("thread").Returns(messages);
        return (host, new FabrCoreChatHistoryProvider(host, "thread"));
    }
}

