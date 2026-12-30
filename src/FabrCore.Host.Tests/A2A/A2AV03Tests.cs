using System.Net;
using System.Text.Json;
using FabrCore.Host.Testing;

namespace FabrCore.Host.Tests.A2A;

/// <summary>An agent published as A2A 0.3, which is all that Copilot Studio accepts.</summary>
[TestClass]
public sealed class A2AV03Tests
{
    private static Dictionary<string, string?> Config() => new()
    {
        ["A2A:Enabled"] = "true",
        ["A2A:PublicBaseUrl"] = "https://agents.contoso.com",
        ["A2A:Authentication:Mode"] = "ApiKey",
        ["A2A:Authentication:ApiKey:Keys:0:Value"] = "test-key",
        ["A2A:Agents:0:Name"] = "older",
        ["A2A:Agents:0:AgentType"] = "botanical-agent",
        ["A2A:Agents:0:ProtocolVersion"] = "0.3",
        ["A2A:Agents:1:Name"] = "newer",
        ["A2A:Agents:1:AgentType"] = "botanical-agent",
    };

    /// <summary>Copilot Studio sends no version header, so these tests don't either.</summary>
    private static async Task<FabrCoreA2ATestHost> StartAsync(Dictionary<string, string?>? config = null)
    {
        var host = await A2ATestHost.StartAsync(config ?? Config());
        host.Client.DefaultRequestHeaders.Remove("A2A-Version");
        return host;
    }

    // The fields that Copilot Studio sent in December 2026.
    private static string Message(string method = "message/send") => JsonSerializer.Serialize(new
    {
        jsonrpc = "2.0",
        id = "call-1",
        method,
        @params = new
        {
            message = new
            {
                kind = "message", messageId = "m-1", contextId = "c-1", role = "user",
                parts = new[] { new { kind = "text", text = "Which plant needs more light?" } },
                metadata = new Dictionary<string, object> { ["copilotstudio.microsoft.com/a2a/chathistory"] = Array.Empty<object>() },
            },
        },
    });

    private static string Call(string method, string id)
        => JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 2, method, @params = new { id } });

    private static async Task<JsonElement> PostAsync(FabrCoreA2ATestHost host, string path, string json)
    {
        var response = await host.PostJsonAsync(path, json, "test-key");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("application/json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.Clone();
    }

    private static int ErrorCode(JsonElement body) => body.GetProperty("error").GetProperty("code").GetInt32();

    [TestMethod]
    public async Task Card_OffersOnly03_AndTheOtherAgentKeepsIts10Card()
    {
        await using var host = await StartAsync();

        foreach (var path in new[] { "/a2a/older/.well-known/agent-card.json", "/a2a/older/message:stream/.well-known/agent.json", "/a2a/older" })
        {
            using var card = await host.GetJsonAsync(path);
            var root = card.RootElement;
            Assert.AreEqual("0.3.0", root.GetProperty("protocolVersion").GetString());
            Assert.AreEqual("https://agents.contoso.com/a2a/older", root.GetProperty("url").GetString());
            Assert.AreEqual("JSONRPC", root.GetProperty("preferredTransport").GetString());
            var only = root.GetProperty("additionalInterfaces").EnumerateArray().Single();
            Assert.AreEqual("JSONRPC", only.GetProperty("transport").GetString());
            Assert.AreEqual("apiKey", root.GetProperty("securitySchemes").GetProperty("apiKey").GetProperty("type").GetString());
            Assert.AreEqual(1, root.GetProperty("security").GetArrayLength());
            // Copilot Studio refuses a card that mentions 1.0 at all.
            Assert.IsFalse(root.TryGetProperty("supportedInterfaces", out _));
            Assert.IsFalse(root.TryGetProperty("securityRequirements", out _));
        }

        using var newer = await host.GetJsonAsync("/a2a/newer/.well-known/agent-card.json");
        Assert.IsTrue(newer.RootElement.TryGetProperty("supportedInterfaces", out _));
        Assert.IsFalse(newer.RootElement.TryGetProperty("protocolVersion", out _));

        using var catalog = await host.GetJsonAsync("/a2a");
        CollectionAssert.AreEquivalent(new[] { "older 0.3", "newer 1.0" }, catalog.RootElement.GetProperty("agents").EnumerateArray()
            .Select(a => $"{a.GetProperty("name").GetString()} {a.GetProperty("protocolVersion").GetString()}").ToArray());
    }

    [TestMethod]
    [DataRow("/a2a/older")]
    [DataRow("/a2a/older/message:stream")]
    public async Task MessageSend_AnswersWithAnUnwrapped03Task(string path)
    {
        await using var host = await StartAsync();
        host.AgentService.Reply = "The tomato.";

        var body = await PostAsync(host, path, Message());

        Assert.AreEqual("call-1", body.GetProperty("id").GetString());
        var task = body.GetProperty("result");
        Assert.AreEqual("task", task.GetProperty("kind").GetString());
        Assert.AreEqual("c-1", task.GetProperty("contextId").GetString());
        Assert.AreEqual("completed", task.GetProperty("status").GetProperty("state").GetString());
        var part = task.GetProperty("artifacts")[0].GetProperty("parts")[0];
        Assert.AreEqual("text", part.GetProperty("kind").GetString());
        Assert.AreEqual("The tomato.", part.GetProperty("text").GetString());

        var sent = host.AgentService.Sends.Single().Message;
        Assert.AreEqual("Which plant needs more light?", sent.Message);
        StringAssert.Contains(sent.Args!["A2A:Metadata"], "chathistory");
    }

    [TestMethod]
    public async Task MessageSend_CanAnswerWithAnUnwrapped03Message()
    {
        var config = Config();
        config["A2A:Interop:ResultShape"] = "Message";
        await using var host = await StartAsync(config);

        var message = (await PostAsync(host, "/a2a/older", Message())).GetProperty("result");

        Assert.AreEqual("message", message.GetProperty("kind").GetString());
        Assert.AreEqual("agent", message.GetProperty("role").GetString());
        Assert.AreEqual("text", message.GetProperty("parts")[0].GetProperty("kind").GetString());
    }

    [TestMethod]
    public async Task MessageStream_SendsUnwrapped03Events_AndMarksTheLastOne()
    {
        await using var host = await StartAsync();

        var response = await host.PostJsonAsync("/a2a/older", Message("message/stream"), "test-key");
        Assert.AreEqual("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        var events = (await response.Content.ReadAsStringAsync()).Split('\n').Where(l => l.StartsWith("data: ", StringComparison.Ordinal))
            .Select(l => JsonSerializer.Deserialize<JsonElement>(l[6..]).GetProperty("result")).ToList();

        Assert.AreEqual("task", events[0].GetProperty("kind").GetString());
        Assert.IsTrue(events.Any(e => e.GetProperty("kind").GetString() == "artifact-update"));
        Assert.AreEqual("status-update", events[^1].GetProperty("kind").GetString());
        Assert.IsTrue(events[^1].GetProperty("final").GetBoolean());
        Assert.AreEqual("completed", events[^1].GetProperty("status").GetProperty("state").GetString());
    }

    [TestMethod]
    public async Task TaskMethods_HaveTheir03Names()
    {
        await using var host = await StartAsync();
        var id = (await PostAsync(host, "/a2a/older", Message())).GetProperty("result").GetProperty("id").GetString()!;

        Assert.AreEqual(id, (await PostAsync(host, "/a2a/older", Call("tasks/get", id))).GetProperty("result").GetProperty("id").GetString());
        Assert.AreEqual(-32002, ErrorCode(await PostAsync(host, "/a2a/older", Call("tasks/cancel", id))));
        Assert.AreEqual(-32004, ErrorCode(await PostAsync(host, "/a2a/older", Call("tasks/resubscribe", id))));
        Assert.AreEqual(-32001, ErrorCode(await PostAsync(host, "/a2a/older", Call("tasks/get", "unknown"))));
        Assert.AreEqual(-32003, ErrorCode(await PostAsync(host, "/a2a/older", Call("tasks/pushNotificationConfig/get", id))));
        // The task belongs to the agent it was made with, whatever the version.
        host.Client.DefaultRequestHeaders.Add("A2A-Version", "1.0");
        Assert.AreEqual(-32001, ErrorCode(await PostAsync(host, "/a2a/newer", Call("GetTask", id))));
    }

    [TestMethod]
    public async Task EachAgentSpeaksOnlyItsOwnVersion()
    {
        await using var host = await StartAsync();

        // Names of the other version.
        Assert.AreEqual(-32601, ErrorCode(await PostAsync(host, "/a2a/older", Message("SendMessage"))));
        // No header means 0.3, which a 1.0 agent doesn't speak.
        Assert.AreEqual(-32009, ErrorCode(await PostAsync(host, "/a2a/newer", Message())));

        host.Client.DefaultRequestHeaders.Add("A2A-Version", "0.3");
        Assert.IsTrue((await PostAsync(host, "/a2a/older", Message())).TryGetProperty("result", out _));

        host.Client.DefaultRequestHeaders.Remove("A2A-Version");
        host.Client.DefaultRequestHeaders.Add("A2A-Version", "1.0");
        var refused = await PostAsync(host, "/a2a/older", Message());
        Assert.AreEqual(-32009, ErrorCode(refused));
        Assert.AreEqual("0.3", refused.GetProperty("error").GetProperty("data").GetProperty("supportedVersions")[0].GetString());
        Assert.AreEqual(1, host.AgentService.Sends.Count);
    }

    [TestMethod]
    public async Task CallsStillNeedACredential()
    {
        await using var host = await StartAsync();

        Assert.AreEqual(HttpStatusCode.Unauthorized, (await host.PostJsonAsync("/a2a/older", Message())).StatusCode);
        Assert.AreEqual(0, host.AgentService.Sends.Count);
    }

    [TestMethod]
    public async Task Defaults_ApplyToAgentsThatSayNothing()
    {
        var config = Config();
        config["A2A:Agents:0:ProtocolVersion"] = null;
        config["A2A:Agents:1:ProtocolVersion"] = "1.0";
        config["A2A:Defaults:ProtocolVersion"] = "0.3";
        await using var host = await StartAsync(config);

        using var older = await host.GetJsonAsync("/a2a/older/card");
        using var newer = await host.GetJsonAsync("/a2a/newer/card");
        Assert.AreEqual("0.3.0", older.RootElement.GetProperty("protocolVersion").GetString());
        Assert.IsTrue(newer.RootElement.TryGetProperty("supportedInterfaces", out _));
    }

    [TestMethod]
    [DataRow("A2A:Agents:0:ProtocolVersion")]
    [DataRow("A2A:Defaults:ProtocolVersion")]
    public async Task AnUnknownVersion_StopsTheHostFromStarting(string key)
    {
        var config = Config();
        config[key] = "0.2";
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => A2ATestHost.StartAsync(config));
        StringAssert.Contains(error.Message, "ProtocolVersion");
    }
}
