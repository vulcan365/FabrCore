using FabrCore.Core;
using FabrCore.Core.Acl;
using FabrCore.Host;
using FabrCore.Host.Configuration;
using FabrCore.Host.Services;
using FabrCore.Sdk;
using FabrCore.Sdk.Agents;
using FabrCore.Sdk.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace FabrCore.WorkAgent.EvalConsole;

internal sealed class TestConfigurationStore : IFabrCoreConfigurationStore
{
    public bool SupportsWrites => false;
    public Task<FabrCoreConfiguration> GetConfigurationAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(new FabrCoreConfiguration { ModelConfigurations = [
            new() { Name="default",Provider="OpenAI",Uri="https://example.invalid",ApiKeyAlias="",Model="test",ContextWindowTokens=8192 },
            new() { Name="embeddings",Provider="OpenAI",Uri="https://example.invalid",ApiKeyAlias="",Model="test-embeddings" }] });
    public Task SaveConfigurationAsync(FabrCoreConfiguration configuration, CancellationToken cancellationToken=default)
        => throw new NotSupportedException();
}

internal static class Recovery
{
    // Exercise SQL memory integration without depending on an external embedding deployment.
    private sealed class TestEmbeddings : IEmbeddings
    {
        public Task<Embedding<float>> GetEmbeddings(string text)
        {
            var vector = new float[1536];
            vector[0] = 1;
            return Task.FromResult(new Embedding<float>(vector));
        }
        public async Task<IReadOnlyList<Embedding<float>>> GetBatchEmbeddings(IReadOnlyList<string> texts) =>
            await Task.WhenAll(texts.Select(GetEmbeddings));
    }

    public static async Task<List<Check>> Run(string output, string goal, int duration, CancellationToken ct)
    {
        var id = "eval" + Guid.NewGuid().ToString("N")[..14];
        var checks = new List<Check>();
        foreach (var stage in duration > 0 ? new[] { "before", "after" } : new[] { "scheduled", "before", "after" })
        {
            string owner = id + stage;
            string path = Path.GetFullPath(Path.Combine(output,owner));
            File.WriteAllText(path + ".goal", goal);
            async Task<int> Launch(string phase)
            {
                var start = new ProcessStartInfo("dotnet") { UseShellExecute = false };
                foreach (var arg in new[] { typeof(Recovery).Assembly.Location, "child", phase, owner, path, duration.ToString() })
                    start.ArgumentList.Add(arg);
                using var child = Process.Start(start)!;
                try { await child.WaitForExitAsync(ct); }
                finally { if (!child.HasExited) child.Kill(entireProcessTree:true); }
                return child.ExitCode;
            }
            var code = await Launch(stage);
            if (code != (stage == "before" ? 72 : stage == "scheduled" ? 74 : 73))
                throw new InvalidOperationException($"Unexpected exit {code}.");
            var count = File.Exists(path) ? File.ReadAllLines(path).Length : 0;
            checks.Add(new(stage + "/interruption", count == (stage == "before" ? 0 : 1), $"writes={count}"));
            var result = await Launch("restart");
            if (result is not (0 or 2)) throw new InvalidOperationException("Host restart failed.");
            count = File.Exists(path) ? File.ReadAllLines(path).Length : 0;
            checks.Add(new(stage + "/recovery", result == 0, "check terminal status after restart"));
            if (stage == "scheduled")
            {
                var times = File.ReadAllLines(path).Select(long.Parse).ToList();
                checks.Add(new(stage + "/checks", times.Count == 2 && times[1] - times[0] >= 60,
                    $"reads={times.Count}, elapsed={times.Last() - times.First()}s"));
            }
            else checks.Add(new(stage + "/effects", count == 1, $"writes={count}"));
            if (duration > 0)
            {
                var soak = await Launch("soak");
                if (soak is not (0 or 2)) throw new InvalidOperationException("Soak host failed.");
                checks.Add(new(stage + "/sustained", soak == 0, $"workload seconds={duration}"));
            }
        }
        return checks;
    }

    public static async Task<int> Child(IConfiguration config, string phase, string owner, string path, int seconds)
    {
        var connection = config.GetConnectionString("WorkAgentEvalDb");
        if (string.IsNullOrEmpty(connection) || !new SqlConnectionStringBuilder(connection).InitialCatalog.Contains("WorkAgentEval",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Provide ConnectionStrings__WorkAgentEvalDb with a dedicated WorkAgentEval database.");
        ReviewTools.Ledger = path;
        ReviewTools.Crash = phase == "after";
        bool scheduled = owner.EndsWith("scheduled", StringComparison.Ordinal);
        if (scheduled && phase == "restart") ReviewTools.Reads = 2;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            { EnvironmentName = "Development", ApplicationName = typeof(FabrCoreHostExtensions).Assembly.GetName().Name });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?> {
            ["FabrCore:AdminAuthentication:ApiKey"] = Guid.NewGuid().ToString("N"),
            ["FabrCore:Host:AllowedWebSocketOrigins:0"] = "http://localhost",
            ["FabrCore:Orleans:ClusteringMode"] = "SqlServer",
            ["FabrCore:Orleans:ClusterId"] = owner,
            ["FabrCore:Orleans:ServiceId"] = owner,
            ["FabrCore:Orleans:ConnectionString"] = connection,
            ["ConnectionStrings:FabrCore"] = connection
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.AddFabrCoreServer(new FabrCoreServerOptions
            { AdditionalAssemblies = [typeof(ReviewTools).Assembly, typeof(FabrCoreWorkAgent).Assembly] }
            .UseConfigurationStore<TestConfigurationStore>());
        builder.Services.AddSingleton<IEmbeddings,TestEmbeddings>();
        builder.Services.AddSingleton<IFabrCoreChatClientService>(new FakeChatClientService(new Script { CrashBefore = phase == "before", Poll = scheduled })
            { ModelConfiguration = new() { Name="default",Provider="OpenAI",Uri="https://example.invalid",ApiKeyAlias="",Model="test",ContextWindowTokens=8192 } });
        await using var app = builder.Build();
        app.UseFabrCoreServer();
        await app.StartAsync();
        try
        {
            var agents = app.Services.GetRequiredService<IFabrCoreAgentService>();
            const string handle = "review";
            var target = owner + ":" + handle;
            Console.WriteLine($"Host started ({phase}, {owner})");
            if (phase == "soak")
            {
                var elapsed = Stopwatch.StartNew();
                var submitted = 0;
                var goal = File.ReadAllText(path + ".goal");
                var initial = File.ReadAllLines(path).Length;
                long slowest = 0;
                do
                {
                    var control = Stopwatch.StartNew();
                    await agents.SendAndReceiveMessageAsync(owner,target,new AgentMessage { Message="pause" });
                    await Task.Delay(500);
                    var channel = "run" + submitted;
                    await agents.SendAndReceiveMessageAsync(owner,target,new AgentMessage { Channel=channel,Message=goal });
                    await Task.Delay(500);
                    if (File.ReadAllLines(path).Length != initial + submitted) return 2;
                    await agents.SendAndReceiveMessageAsync(owner,target,new AgentMessage { Message="resume" });
                    slowest = Math.Max(slowest,control.ElapsedMilliseconds);
                    submitted++;
                    bool finished = false;
                    for (int i = 0; i < 40 && !finished; ++i)
                    {
                        await Task.Delay(500);
                        var statusReply = await agents.SendAndReceiveMessageAsync(owner,target,
                            new AgentMessage { Channel=channel, Message="status", MessageType="work.status.get" });
                        finished = statusReply.Data != null &&
                            JsonDocument.Parse(statusReply.Data).RootElement.GetProperty("status").GetString() == "completed";
                    }
                    if (!finished || File.ReadAllLines(path).Length != initial + submitted) return 2;
                    File.WriteAllText(path + ".metrics.json", JsonSerializer.Serialize(new { submitted, slowestCycleMs=slowest,
                        elapsedSeconds=elapsed.Elapsed.TotalSeconds, writes=ReviewTools.Writes }));
                    await Task.Delay(1500);
                } while (elapsed.Elapsed.TotalSeconds < seconds);
                return 0;
            }
            if (phase != "restart")
            {
                await app.Services.GetRequiredService<IAclEntityStore>().UpsertPrincipalAsync(new() { Handle=owner, DisplayName=owner, Description="Evaluation" });
                var health = await agents.ConfigureAgentAsync(owner, new AgentConfiguration
                    { Handle=handle, AgentType="work-agent", Tools=[scheduled ? "check-review" : "record-review"] });
                if (health.State != HealthState.Healthy) throw new InvalidDataException("Agent configuration failed " + health.State);
                var reply = await agents.SendAndReceiveMessageAsync(owner,target,new AgentMessage { Message=scheduled ?
                    "Check review 431 until complete." : File.ReadAllText(path+".goal") });
                Console.WriteLine($"Request acknowledged ({reply.Message?.Contains("saved")})");
                if (scheduled)
                {
                    for (int i=0; i<40; ++i)
                    {
                        await Task.Delay(500);
                        var saved = await agents.SendAndReceiveMessageAsync(owner,target,
                            new AgentMessage { MessageType="work.status.get", Message="status" });
                        if (saved.Data != null && JsonDocument.Parse(saved.Data).RootElement.GetProperty("status").GetString() == "scheduled")
                            Environment.Exit(74);
                    }
                    return 2;
                }
                await Task.Delay(TimeSpan.FromSeconds(25));
                return 2;
            }
            // Give the durable reminder time to wake the grain without a user message.
            await Task.Delay(TimeSpan.FromSeconds(80));
            bool before = owner.EndsWith("before",StringComparison.Ordinal);
            bool automatic = scheduled ? File.ReadAllLines(path).Length == 2 : !before || File.Exists(path);
            var snapshot = await agents.SendAndReceiveMessageAsync(owner,target,new AgentMessage { MessageType="work.status.get",Message="status" });
            if (snapshot.Data == null) return 2;
            var status = JsonDocument.Parse(snapshot.Data).RootElement.GetProperty("status").GetString();
            Console.WriteLine($"Recovered {status}");
            return automatic && status == (before || scheduled ? "completed" : "waiting") ? 0 : 2;
        }
        finally { await app.StopAsync(); }
    }
}
