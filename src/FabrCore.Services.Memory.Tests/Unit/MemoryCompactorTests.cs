using FabrCore.Sdk;
using FabrCore.Services.Memory.Tests.Infrastructure;
using FabrCore.Services.Memory.Abstractions;
using FabrCore.Services.Memory.Configuration;
using FabrCore.Services.Memory.Models;
using FabrCore.Services.Memory.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace FabrCore.Services.Memory.Tests.Unit;

[TestClass]
public sealed class MemoryCompactorTests
{
    [TestMethod]
    public async Task Deduplication_ArchivesOriginalWithoutDeletingWhenModelUnavailable()
    {
        var store = Substitute.For<IMemoryStore>();
        var index = Substitute.For<IMemoryIndexManager>();
        var older = new MemoryEntry { Id = Guid.NewGuid(), Title = "Old", Type = MemoryType.Fact, UpdatedAt = DateTime.UtcNow.AddDays(-1) };
        var newer = new MemoryEntry { Id = Guid.NewGuid(), Title = "New", Type = MemoryType.Fact, UpdatedAt = DateTime.UtcNow };
        store.FindDuplicatePairsAsync("scope", Arg.Any<double>(), null, Arg.Any<CancellationToken>()).Returns(new[] { (older.Id, newer.Id, 0.01d) });
        store.GetEntityByIdAsync("scope", older.Id, Arg.Any<CancellationToken>()).Returns(older);
        store.GetEntityByIdAsync("scope", newer.Id, Arg.Any<CancellationToken>()).Returns(newer);
        using var services = new ServiceCollection().BuildServiceProvider();
        var compactor = new MemoryCompactor(store, index, Substitute.For<IMemorySummaryTree>(), new AgentMemoryOptions(), services, NullLoggerFactory.Instance);
        Assert.AreEqual(1, await compactor.DeduplicateAsync("scope"));
        Assert.AreEqual(MemoryTemperature.Cold, older.Temperature);
        await store.Received(1).UpdateEntityAsync("scope", older, Arg.Any<CancellationToken>());
        await store.DidNotReceive().DeleteEntityAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await index.Received(1).RemoveIndexEntryAsync("scope", older.Id, Arg.Any<CancellationToken>());
        Assert.AreEqual(0, await compactor.DeduplicateAsync("scope"), "Already archived sources must not be consolidated again.");
    }

    [TestMethod]
    public async Task AgePruningOnlyArchivesConfidentExpiredCandidatesOutsideHotIndex()
    {
        var store = Substitute.For<IMemoryStore>();
        var index = Substitute.For<IMemoryIndexManager>();
        var records = Enumerable.Range(0, 4).Select(i => new MemoryHeader { MemoryId = Guid.NewGuid(),
            Title = "Record " + i, Type = i == 0 ? MemoryType.Instruction : MemoryType.Fact,
            UpdatedAt = DateTime.UtcNow.AddYears(-1) }).ToList();
        store.GetHeadersAsync("scope", Arg.Any<int>(), null, Arg.Any<CancellationToken>()).Returns(records);
        index.GetIndexAsync("scope", Arg.Any<CancellationToken>()).Returns(new MemoryIndex
            { Entries = [new MemoryIndexEntry { MemoryId = records[1].MemoryId }] });
        var entry = new MemoryEntry { Id = records[2].MemoryId };
        store.GetEntityByIdAsync("scope", entry.Id, Arg.Any<CancellationToken>()).Returns(entry);
        var decision = new FakeDecision("""{"m0":{"noul":0.99},"m1":{"noul":0.65}}""");
        var chat = FakeChatClient.WithText("unused");
        using var services = new ServiceCollection().AddSingleton<IFabrCoreChatClientService>(
            new TestChatClientService(chat) { Decision = decision }).BuildServiceProvider();
        var compactor = new MemoryCompactor(store, index, Substitute.For<IMemorySummaryTree>(),
            new(), services, NullLoggerFactory.Instance);
        Assert.AreEqual(1, await compactor.PruneStaleAsync("scope"));
        Assert.AreEqual(MemoryTemperature.Cold, entry.Temperature);
        var state = decision.Requests.Single().State.ToJsonString();
        Assert.IsFalse(state.Contains("Record 0") || state.Contains("Record 1"));
        await store.DidNotReceive().GetEntityByIdAsync("scope", records[3].MemoryId, Arg.Any<CancellationToken>());
        Assert.AreEqual(0, chat.CallCount);
    }

    [TestMethod]
    public async Task AgePruning_PreservesStandingInstructionsWithoutModel()
    {
        var store = Substitute.For<IMemoryStore>();
        var index = Substitute.For<IMemoryIndexManager>();
        store.GetHeadersAsync("scope", Arg.Any<int>(), null, Arg.Any<CancellationToken>()).Returns(new[] {
            new MemoryHeader { MemoryId = Guid.NewGuid(), Type = MemoryType.Instruction, UpdatedAt = DateTime.UtcNow.AddYears(-1) } });
        index.GetIndexAsync("scope", Arg.Any<CancellationToken>()).Returns(new MemoryIndex());
        using var services = new ServiceCollection().BuildServiceProvider();
        var compactor = new MemoryCompactor(store, index, Substitute.For<IMemorySummaryTree>(), new AgentMemoryOptions(), services, NullLoggerFactory.Instance);
        Assert.AreEqual(0, await compactor.PruneStaleAsync("scope"));
        await store.DidNotReceive().UpdateEntityAsync(Arg.Any<string>(), Arg.Any<MemoryEntry>(), Arg.Any<CancellationToken>());
    }
}
