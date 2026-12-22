using System.Net;
using FabrCore.Connections;
using FabrCore.Core;
using FabrCore.Sdk.Tests.Infrastructure;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FabrCore.Sdk.Tests;

[TestClass]
public sealed class AgentConnectionToolTests
{
    [TestMethod]
    public async Task GraphSampleUsesConfiguredBindingAndFixedMailboxOnEachCall()
    {
        var broker = new RecordingBroker();
        using var services = Services(broker);
        var proxy = new Proxy(services, "alice:inbox");
        var mail = await proxy.Resolve("mail");
        Assert.IsNull(services.GetService<IAgentConnections>());
        Assert.IsEmpty(broker.Calls);
        Assert.IsFalse(mail.JsonSchema.GetProperty("properties").EnumerateObject().Any());

        for (int i = 0; i < 2; i++)
        {
            var result = await mail.InvokeAsync(new() { ["mailbox"] = "other@test.com" });
            StringAssert.Contains(result!.ToString()!, "2026-04-01");
        }
        Assert.HasCount(2, broker.Calls);
        foreach (var call in broker.Calls)
        {
            Assert.AreEqual(new ConnectionCaller("alice", "alice:inbox", "mail-reader"), call.Caller);
            Assert.AreEqual(new ConnectionBinding("mail-service-principal", "mail-service"), call.Binding);
            Assert.AreEqual("graph", call.Resource);
            Assert.AreEqual("/v1.0/users/user%40test.com/mailFolders/inbox/messages", call.Handler.Path);
            Assert.IsTrue(call.Handler.Disposed);
        }
    }

    [TestMethod]
    public async Task ToolParametersArePrivateAndBoundToEachProxyIncludingSpecialists()
    {
        var broker = new RecordingBroker();
        using var services = Services(broker);
        var alice = new Proxy(services, "alice:first");
        var bob = new Proxy(services, "bob:second");
        var first = await alice.Resolve();
        var second = await bob.Specialist();
        var plugin = await bob.Resolve("connection-test");
        foreach (var tool in new[] { first, second, plugin, first })
        {
            var properties = tool.JsonSchema.GetProperty("properties");
            CollectionAssert.AreEqual(new[] { "since" }, properties.EnumerateObject().Select(p => p.Name).ToArray());
            var result = await tool.InvokeAsync(new() { ["since"] = "2026-03-31T00:00:00Z", ["connections"] = "forged" });
            Assert.AreEqual("True", result?.ToString());
        }
        CollectionAssert.AreEqual(new[] { "alice:first", "bob:second", "bob:second", "alice:first" },
            broker.Calls.Select(c => c.Caller.Agent).ToArray());
        foreach (var call in broker.Calls)
        {
            Assert.AreEqual("mail-reader", call.Caller.AgentType);
            Assert.AreEqual(new ConnectionBinding(call.Caller.Principal, "$agent-identity"), call.Binding);
        }
    }

    [TestMethod]
    public async Task GuardRunsAtInvocationAndDisabledBrokerDoesNotPreventResolution()
    {
        using var services = Services();
        var proxy = new Proxy(services, "alice:inbox");
        var mail = await proxy.Resolve("mail");
        var tool = await proxy.Resolve();
        var prior = AdminDiagnosticContext.Current.Value;
        try
        {
            AdminDiagnosticContext.Current.Value = new()
            {
                Session = new() { Id = "s" }, Turn = new() { Id = "t", Message = "inspect" },
                ReadAsync = (_, _) => Task.FromResult("{}")
            };
            foreach (var function in new[] { mail, tool })
            {
                var denied = await Assert.ThrowsAsync<ConnectionException>(
                    () => function.InvokeAsync(new() { ["since"] = "2026-03-31T00:00:00Z" }).AsTask());
                Assert.AreEqual("access-denied", denied.Code);
            }
        }
        finally { AdminDiagnosticContext.Current.Value = prior; }

        var disabled = await Assert.ThrowsAsync<ConnectionException>(() => mail.InvokeAsync(new()).AsTask());
        Assert.AreEqual("feature-disabled", disabled.Code);
    }

    [TestMethod]
    public async Task DirectRegistryDoesNotInventACallerOrExposeConnectionParameters()
    {
        using var services = Services(new RecordingBroker());
        var registry = services.GetRequiredService<FabrCoreToolRegistry>();
        var host = new FakeAgentHost("alice:inbox");
        var tools = await registry.ResolveToolsAsync(services, ["connection-test"], ["has-mail-since"], new(), host);
        Assert.IsEmpty(tools);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            registry.ResolveToolScopeAsync(services, [], ["has-mail-since"], new(), host));
    }

    [PluginAlias("connection-test")]
    public sealed class TestPlugin : IFabrCorePlugin
    {
        private IAgentConnections? bound;

        public Task InitializeAsync(AgentConfiguration config, IServiceProvider serviceProvider)
        {
            bound = serviceProvider.GetService<IAgentConnections>();
            return Task.CompletedTask;
        }

        [System.ComponentModel.Description("Test plugin parameter binding.")]
        public Task<bool> Check(DateTimeOffset since, IAgentConnections connections, CancellationToken ct)
        {
            Assert.AreSame(bound, connections);
            return GraphMailTools.HasMailSince(since, connections, ct);
        }
    }

    private static ServiceProvider Services(IConnectionService? broker = null)
    {
        var services = new ServiceCollection();
        if (broker != null) services.AddSingleton(broker);
        return services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddSingleton<IFabrCoreChatClientService>(new FakeChatClientService(FakeChatClient.WithTextResponse("unused")))
            .AddSingleton(new FabrCoreToolRegistry(NullLogger<FabrCoreToolRegistry>.Instance, [typeof(GraphMailPlugin).Assembly]))
            .BuildServiceProvider();
    }

    private sealed class Proxy(IServiceProvider services, string handle)
        : FabrCoreAgentProxy(new AgentConfiguration
        {
            Handle = handle, AgentType = "mail-reader",
            Args = new()
            {
                ["mail:Mailbox"] = "user@test.com",
                ["connections"] = """
                    {
                      "mail": {"ownerPrincipal":"mail-service-principal","name":"mail-service"},
                      "$agent-identity": {"ownerPrincipal":"other","name":"ignore"}
                    }
                    """
            }
        }, services, new FakeAgentHost(handle))
    {
        public async Task<AIFunction> Resolve(string? plugin = null)
        {
            config.Plugins = plugin == null ? [] : [plugin];
            config.Tools = plugin == null ? ["has-mail-since"] : [];
            return (AIFunction)(await ResolveConfiguredToolsAsync()).Single();
        }

        public async Task<AIFunction> Specialist() => (AIFunction)(await ResolveInternalAgentToolsAsync(new()
        {
            ScopeName = "private", Tools = ["has-mail-since"],
            ToolRisks = new Dictionary<string, InternalAgentToolRisk> { ["HasMailSince"] = InternalAgentToolRisk.Read }
        })).Tools.Single();

        public override Task OnInitialize() => Task.CompletedTask;
        public override Task<AgentMessage> OnMessage(AgentMessage message) => Task.FromResult(message.Response());
    }

    private sealed class RecordingBroker : IConnectionService
    {
        public List<(ConnectionCaller Caller, ConnectionBinding Binding, string Resource, GraphHandler Handler)> Calls { get; } = [];
        public Task<HttpClient> GetHttpClientAsync(ConnectionCaller caller, ConnectionBinding binding, string resource,
            Func<string, Task> notify, CancellationToken cancellationToken = default)
        {
            var handler = new GraphHandler();
            Calls.Add((caller, binding, resource, handler));
            return Task.FromResult(new HttpClient(handler) { BaseAddress = new Uri("https://graph.microsoft.com/v1.0/") });
        }

        public Task<HttpClient> GetHttpClientAsync(string principal, string agent, ConnectionBinding binding, string resource,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> GetSessionVersionAsync(string principal, string agent, ConnectionBinding binding,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ConnectionAccessToken> GetAccessTokenAsync(string principal, string agent, ConnectionBinding binding,
            string resource, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class GraphHandler : HttpMessageHandler
    {
        public string? Path { get; private set; }
        public bool Disposed { get; private set; }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Path = request.RequestUri!.AbsolutePath;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"value":[{"receivedDateTime":"2026-04-01T08:00:00Z"}]}""")
            });
        }
    }
}
