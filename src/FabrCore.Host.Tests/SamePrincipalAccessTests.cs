using System.Collections.Concurrent;
using FabrCore.Core;
using FabrCore.Core.Acl;
using FabrCore.Core.Streaming;
using FabrCore.Host.Services;
using FabrCore.Sdk;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FabrCore.Host.Tests;

/// <summary>
/// Agents of one owner may message each other, until a rule says no. Such a rule counts on every way from one agent to another,
/// and in Enforce mode only. Real agents send here, through the host's own grains.
/// </summary>
[TestClass, DoNotParallelize]
public sealed class SamePrincipalAccessTests
{
    private const string Owner = "acl-owner", Sender = $"{Owner}:sender", Closed = $"{Owner}:closed", Open = $"{Owner}:open";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static readonly Rules Acl = new();
    private static WebApplication _app = null!;

    internal static readonly ConcurrentDictionary<string, TaskCompletionSource> Heard = new();

    [ClassInitialize]
    public static async Task StartAsync(TestContext _)
    {
        _app = DatabaseModeTests.BuildHost("Development", configureServices: services =>
            services.AddSingleton<IAclEvaluator>(new AclEvaluator(Acl, Options.Create(Acl.Options), NullLogger<AclEvaluator>.Instance)));
        await _app.StartAsync();
        foreach (var handle in new[] { "sender", "closed", "open" })
            await _app.Services.GetRequiredService<IFabrCoreAgentService>().ConfigureAgentAsync(Owner, new AgentConfiguration { Handle = handle, AgentType = "acl-relay", Models = "default" });
    }

    [ClassCleanup]
    public static async Task StopAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    [TestInitialize]
    public void OneRule() => Acl.Set(AclEnforcementMode.Enforce, Rule("agent.message.deny", Closed));

    [TestMethod]
    [DataRow("ask", "closed")]
    [DataRow("ask", Closed)]
    [DataRow("tell", "closed")]
    [DataRow("tell", Closed)]
    [DataRow("event", "closed")]
    [DataRow("event", Closed)]
    public async Task ADenyRuleStopsAnAgentOfTheSameOwner(string way, string target)
        => StringAssert.StartsWith(await SendAsync(way, target), nameof(AclDeniedException));

    [TestMethod]
    [DataRow("ask")]
    [DataRow("tell")]
    [DataRow("event")]
    public async Task WithoutARuleAgentsOfOneOwnerReachEachOther(string way)
        => Assert.AreEqual("sent", await SendAsync(way, "open"));

    [TestMethod]
    [DataRow("ask")]
    [DataRow("tell")]
    [DataRow("event")]
    public async Task AnAllowRuleChangesNothingWithinOneOwner(string way)
    {
        Acl.Set(AclEnforcementMode.Enforce, Rule("agent.message.allow", Open));
        Assert.AreEqual("sent", await SendAsync(way, "open"));
        Assert.AreEqual("sent", await SendAsync(way, "closed"));
    }

    [TestMethod]
    [DataRow(AclEnforcementMode.AuditOnly)]
    [DataRow(AclEnforcementMode.Disabled)]
    public async Task ADenyRuleBlocksOnlyWhenEnforcing(AclEnforcementMode mode)
    {
        Acl.Set(mode, Rule("agent.message.deny", Closed));
        foreach (var way in new[] { "ask", "tell", "event" })
            Assert.AreEqual("sent", await SendAsync(way, "closed"));
    }

    [TestMethod]
    public async Task AnAgentThatMayMessageNobodyStillReachesItsOwnPerson()
    {
        Acl.Set(AclEnforcementMode.Enforce, Rule("agent.message.deny", "*:*"));
        Assert.AreEqual("sent", await SendAsync("tell-person", Owner));
        StringAssert.StartsWith(await SendAsync("ask", "open"), nameof(AclDeniedException));
    }

    [TestMethod]
    public async Task OnlyADenialIsAudited()
    {
        var audit = _app.Services.GetRequiredService<FabrCore.Core.Auditing.IAuditProvider>();
        await audit.ClearAsync();
        await SendAsync("ask", "open");
        await SendAsync("ask", "closed");
        var between = (await audit.GetEventsAsync()).Where(e => e.SubjectAgent == Sender).ToList();
        Assert.HasCount(1, between);
        Assert.AreEqual((Closed, true), (between[0].Resource, between[0].WasEnforced));
    }

    [TestMethod]
    public async Task AnAnswerIsNeverBlocked()
    {
        // The one who is asked may not message the one who asks, and still answers.
        Acl.Set(AclEnforcementMode.Enforce, Rule("agent.message.deny", Sender, from: Open));
        Assert.AreEqual("sent", await SendAsync("ask", "open"));
        Assert.AreEqual("sent", await SendAsync("answer", "open"));
    }

    private static PermissionGrant Rule(string permission, string resource, string from = Sender)
        => new() { Subject = new AclSubject { Kind = SubjectKind.Agent, Selector = from }, Permission = permission, Resource = resource };

    /// <summary>Asks the sender to send, and waits until what was let through has arrived.</summary>
    private static async Task<string> SendAsync(string way, string target)
    {
        var id = Guid.NewGuid().ToString("n");
        var heard = Heard[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var agents = _app.Services.GetRequiredService<IFabrCoreAgentService>();
        var said = (await agents.SendAndReceiveMessageAsync(Owner, "sender", $"{way}|{target}|{id}").WaitAsync(Timeout)).Message!;
        if (said == "sent" && way is ("ask" or "tell" or "event"))
            await heard.Task.WaitAsync(Timeout);
        return said;
    }

    private sealed class Rules : IAclSnapshotProvider
    {
        public FabrCoreAclOptions Options { get; } = new() { Mode = AclEnforcementMode.Enforce };
        public AclSnapshot Current { get; private set; } = null!;
        public void Set(AclEnforcementMode mode, params PermissionGrant[] grants)
            => Current = new(new AclSnapshotData { Grants = [.. grants], ModeOverride = mode }, Options.AllPrincipalsGroupId, Options.AllAgentsGroupId);
        public Rules() => Set(AclEnforcementMode.Enforce);
    }
}

[AgentAlias("acl-relay")]
public sealed class AclRelayAgent(AgentConfiguration config, IServiceProvider services, IFabrCoreAgentHost host) : FabrCoreAgentProxy(config, services, host)
{
    public override Task OnInitialize() => Task.CompletedTask;

    public override async Task<AgentMessage> OnMessage(AgentMessage message)
    {
        var reply = message.Response();
        var parts = (message.Message ?? "").Split('|');
        if (parts is not [var way, var target, var id])
        {
            SamePrincipalAccessTests.Heard[message.Message!].TrySetResult();
            return reply;
        }
        try
        {
            switch (way)
            {
                case "ask": await fabrcoreAgentHost.SendAndReceiveMessage(new AgentMessage { ToHandle = target, Message = id }); break;
                case "event": await fabrcoreAgentHost.SendEvent(new EventMessage { Namespace = StreamConstants.AgentEventNamespace, Channel = target, Type = id }); break;
                case "answer": await fabrcoreAgentHost.SendMessage(new AgentMessage { ToHandle = target.Contains(':') ? target : $"acl-owner:{target}", Message = id, Kind = MessageKind.Response }); break;
                default: await fabrcoreAgentHost.SendMessage(new AgentMessage { ToHandle = target, Message = id }); break;
            }
            reply.Message = "sent";
        }
        catch (Exception ex)
        {
            reply.Message = $"{ex.GetType().Name}: {ex.Message}";
        }
        return reply;
    }

    public override Task OnEvent(EventMessage message)
    {
        if (SamePrincipalAccessTests.Heard.TryGetValue(message.Type ?? "", out var heard))
            heard.TrySetResult();
        return Task.CompletedTask;
    }
}
