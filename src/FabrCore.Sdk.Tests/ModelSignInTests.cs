using Azure.AI.OpenAI;
using Azure.Core;
using FabrCore.Core;
using FabrCore.Sdk.Tests.Infrastructure;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FabrCore.Sdk.Tests;

[TestClass]
public sealed class ModelSignInTests
{
    private const string Chat =
        """
        { "id": "resp_1", "object": "response", "created_at": 1, "status": "completed", "model": "luna",
          "output": [ { "type": "message", "id": "msg_1", "role": "assistant", "status": "completed",
                        "content": [ { "type": "output_text", "text": "ready", "annotations": [] } ] } ],
          "usage": { "input_tokens": 3, "output_tokens": 1, "total_tokens": 4 } }
        """;

    private const string Decision =
        """{"model":"Decision-1.1","answers":{"urgent":{"noul":0.8}},"usage":{"input_tokens":41,"output_tokens":2}}""";

    // ── Settings ──

    [TestMethod]
    [DataRow("Azure", "ApiKey", null, "Model 'm' uses ApiKey but has no ApiKeyAlias")]
    [DataRow("Azure", "ManagedIdentity", "key", "Remove ApiKeyAlias, or choose ApiKey")]
    [DataRow("OpenAI", "ManagedIdentity", null, "Provider 'OpenAI' can't use ManagedIdentity")]
    [DataRow("Azure", "ApiKey", "key", null)]
    [DataRow("azure", "ManagedIdentity", null, null)]
    [DataRow("FoundryDecision", "ManagedIdentity", null, null)]
    public void Validator_NamesTheModelAndField(string provider, string authentication, string? alias, string? expected)
    {
        var problem = ModelConfigurationValidator.FindSignInProblem(
            Model(provider, Enum.Parse<ModelAuthentication>(authentication), alias));

        if (expected is null) Assert.IsNull(problem);
        else StringAssert.Contains(problem, expected);
    }

    [TestMethod]
    public void Validator_NeverSendsATokenOverHttp()
    {
        var model = Model("Azure", ModelAuthentication.ManagedIdentity);
        model.Uri = "http://foundry.test";
        StringAssert.Contains(ModelConfigurationValidator.FindSignInProblem(model), "https");
    }

    [TestMethod]
    public void Settings_DefaultToApiKeyAndReadNames()
    {
        var old = JsonSerializer.Deserialize<ModelConfiguration>(
            """{"Name":"m","Provider":"Azure","Uri":"https://a","Model":"x","ApiKeyAlias":"k"}""")!;
        var managed = JsonSerializer.Deserialize<ModelConfiguration>(
            """{"Name":"m","Provider":"Azure","Uri":"https://a","Model":"x","Authentication":"ManagedIdentity","ManagedIdentityClientId":"id"}""")!;

        Assert.AreEqual(ModelAuthentication.ApiKey, old.Authentication);
        Assert.AreEqual(ModelAuthentication.ManagedIdentity, managed.Authentication);
        Assert.IsNull(managed.ApiKeyAlias);
        Assert.AreEqual("id", managed.ManagedIdentityClientId);
        StringAssert.Contains(JsonSerializer.Serialize(managed), "\"ManagedIdentity\"");
    }

    [TestMethod]
    public void DeveloperSignIn_IsOnlyForDevelopmentWithoutAnAzureIdentity()
    {
        static bool Uses(params (string, string)[] values) =>
            ModelCredentialProvider.UsesDeveloperSignIn(name => values.FirstOrDefault(v => v.Item1 == name).Item2);

        Assert.IsTrue(Uses(("ASPNETCORE_ENVIRONMENT", "Development")));
        Assert.IsTrue(Uses(("DOTNET_ENVIRONMENT", "development")));
        Assert.IsFalse(Uses(("ASPNETCORE_ENVIRONMENT", "Development"), ("IDENTITY_ENDPOINT", "http://localhost")));
        Assert.IsFalse(Uses(("ASPNETCORE_ENVIRONMENT", "Production"), ("DOTNET_ENVIRONMENT", "Development")));
        Assert.IsFalse(Uses());
    }

    [TestMethod]
    public async Task Credentials_AreSharedPerIdentityAndDeveloperTokensAreKept()
    {
        var provider = new ModelCredentialProvider(_ => new FakeCredential());
        Assert.AreSame(provider.Get(null), provider.Get(" "));
        Assert.AreSame(provider.Get("A"), provider.Get("a"));
        Assert.AreNotSame(provider.Get(null), provider.Get("a"));

        var inner = new FakeCredential();
        var cached = new ModelCredentialProvider.CachedTokenCredential(inner);
        var context = new TokenRequestContext([ModelCredentialProvider.Scope]);
        await cached.GetTokenAsync(context, default);
        await cached.GetTokenAsync(context, default);
        Assert.AreEqual(1, inner.Requests);

        inner.Lifetime = TimeSpan.FromMinutes(1);
        var expiring = new ModelCredentialProvider.CachedTokenCredential(inner);
        await expiring.GetTokenAsync(context, default);
        await expiring.GetTokenAsync(context, default);
        Assert.AreEqual(3, inner.Requests);
    }

    // ── Azure chat and embeddings ──

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AzureClients_SendTheTokenOrTheKeyAndNeverBoth(bool managed)
    {
        var handler = new Handler(_ => Json(Chat), _ => Json("""
            { "object": "list", "model": "e", "data": [ { "object": "embedding", "index": 0, "embedding": "AACAPwAAAEA=" } ],
              "usage": { "prompt_tokens": 1, "total_tokens": 1 } }
            """));
        var credential = new FakeCredential();
        var client = CreateAzureClient(managed, handler, credential, out var model);

        var chat = await FabrCoreChatClientService.CreateChatClient(client, model).GetResponseAsync("hi");
        var vector = await client.GetEmbeddingClient("e").AsIEmbeddingGenerator().GenerateVectorAsync("hi");

        Assert.AreEqual("ready", chat.Text);
        Assert.AreEqual(2, vector.Length);
        Assert.HasCount(2, handler.Requests);
        foreach (var request in handler.Requests)
        {
            Assert.AreEqual(managed ? "Bearer token" : null, request.Authorization?.ToString());
            Assert.AreEqual(managed ? null : "provider-key", request.ApiKey);
        }
        if (managed) Assert.AreEqual(ModelCredentialProvider.Scope, credential.LastScope);
        else Assert.AreEqual(0, credential.Requests);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Unauthorized)]
    [DataRow(HttpStatusCode.Forbidden)]
    public async Task AzureRefusal_NamesTheModelAndRole(HttpStatusCode status)
    {
        var handler = new Handler(_ => new HttpResponseMessage(status) { Content = new StringContent("{}") });
        var client = CreateAzureClient(managed: true, handler, new FakeCredential(), out var model);

        var error = await Assert.ThrowsAsync<ClientResultException>(
            () => FabrCoreChatClientService.CreateChatClient(client, model).GetResponseAsync("hi"));

        Assert.AreEqual((int)status, error.Status);
        StringAssert.Contains(error.Message, "'m'");
        StringAssert.Contains(error.Message, "Cognitive Services User");
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task ManagedIdentityModel_NeverAsksForAKey()
    {
        var resolver = new Resolver(Model("Azure", ModelAuthentication.ManagedIdentity));
        var service = Service(resolver, new FakeCredential());

        Assert.IsNotNull(await service.GetChatClient("m"));
        Assert.IsNotNull(await service.GetEmbeddingsClient("m"));
        Assert.AreEqual(0, resolver.KeyRequests);
    }

    [TestMethod]
    [DataRow(null, false)]
    [DataRow("true", true)]
    public async Task PromptsAreLoggedOnlyWhenAsked(string? setting, bool expected)
    {
        using var listener = new HttpListener();
        var port = Random.Shared.Next(20000, 60000);
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        var serve = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            context.Response.ContentType = "application/json";
            await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(Chat));
            context.Response.Close();
        });
        var logs = new LogCapture();
        using var factory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        var model = Model("Azure", ModelAuthentication.ApiKey, "key");
        model.Uri = $"http://localhost:{port}";
        var service = new FabrCoreChatClientService(
            Settings((FabrCoreConfigurationKeys.LogModelMessageContent, setting)), factory, new Resolver(model));

        await (await service.GetChatClient("m")).GetResponseAsync("private-prompt");
        await serve;

        Assert.IsNotEmpty(logs.Lines);
        Assert.AreEqual(expected, logs.Lines.Any(line => line.Contains("private-prompt", StringComparison.Ordinal)));
    }

    // ── Decision ──

    [TestMethod]
    public async Task Decision_SendsATokenAndALength()
    {
        var handler = new Handler(_ => Json(Decision));
        var resolver = new Resolver(Model("FoundryDecision", ModelAuthentication.ManagedIdentity));
        var client = await Service(resolver, new FakeCredential()).GetDecisionClient("m", new HttpClient(handler));

        await client.DecideAsync("state", Questions());

        var request = handler.Requests.Single();
        Assert.AreEqual("Bearer token", request.Authorization?.ToString());
        Assert.IsNull(request.ApiKey);
        Assert.IsGreaterThan(0, request.ContentLength ?? 0);
        Assert.AreEqual(0, resolver.KeyRequests);
    }

    [TestMethod]
    [DataRow(408), DataRow(429), DataRow(500), DataRow(502), DataRow(503), DataRow(504)]
    public async Task Decision_TriesAgainWhenBusyThenAnswers(int status)
    {
        var (client, handler, waits) = Decider(_ => Status(status), _ => throw new HttpRequestException("lost"), _ => Json(Decision));

        var result = await client.DecideAsync("state", Questions());

        Assert.AreEqual(0.8, result["answers"]!["urgent"]!["noul"]!.GetValue<double>());
        Assert.HasCount(3, handler.Requests);
        Assert.IsTrue(waits[0].TotalSeconds is >= 0.5 and < 0.75, waits[0].ToString());
        Assert.IsTrue(waits[1].TotalSeconds is >= 1 and < 1.25, waits[1].ToString());
    }

    [TestMethod]
    [DataRow(400), DataRow(401), DataRow(403), DataRow(404)]
    public async Task Decision_NeverRepeatsARefusal(int status)
    {
        var (client, handler, waits) = Decider(_ => Status(status));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.DecideAsync("state", Questions()));

        Assert.AreEqual(status, (int)error.StatusCode!);
        Assert.AreEqual(status is 401 or 403, error.Message.Contains("Cognitive Services User", StringComparison.Ordinal));
        Assert.HasCount(1, handler.Requests);
        Assert.IsEmpty(waits);
    }

    [TestMethod]
    public async Task Decision_StopsAfterThreeTries()
    {
        var (client, handler, _) = Decider(_ => Status(503), _ => Status(503), _ => Status(503), _ => Json(Decision));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.DecideAsync("state", Questions()));

        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, error.StatusCode);
        Assert.HasCount(3, handler.Requests);
    }

    [TestMethod]
    public async Task Decision_HonorsRetryAfterInsideTheTotalTime()
    {
        var (client, _, waits) = Decider(_ => Status(429, retryAfterSeconds: 4), _ => Json(Decision));
        await client.DecideAsync("state", Questions());
        Assert.AreEqual(TimeSpan.FromSeconds(4), waits.Single());

        var (late, handler, noWaits) = Decider(_ => Status(429, retryAfterSeconds: 11), _ => Json(Decision));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => late.DecideAsync("state", Questions()));
        Assert.AreEqual(HttpStatusCode.TooManyRequests, error.StatusCode);
        Assert.HasCount(1, handler.Requests);
        Assert.IsEmpty(noWaits);
    }

    [TestMethod]
    public async Task Decision_CountsTowardTheAgentsTokens()
    {
        var (decision, _, _) = Decider(_ => Json(Decision));
        var agent = new DecisionAgent(new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddSingleton<IFabrCoreChatClientService>(
                new FakeChatClientService(FakeChatClient.WithTextResponse("")) { DecisionClient = decision })
            .BuildServiceProvider());

        var reply = await ((IFabrCoreAgentProxy)agent).InternalOnMessage(new AgentMessage
        {
            FromHandle = "owner1", ToHandle = "owner1:decider", Kind = MessageKind.Request, Message = "go"
        });

        Assert.AreEqual("0.8", reply.Message);
        Assert.AreEqual("41", reply.Args!["_tokens_input"]);
        Assert.AreEqual("2", reply.Args["_tokens_output"]);
        Assert.AreEqual("1", reply.Args["_llm_calls"]);
    }

    private sealed class DecisionAgent(IServiceProvider services) : FabrCoreAgentProxy(
        new AgentConfiguration { Handle = "owner1:decider", AgentType = "decider", Models = "default" },
        services, new FakeAgentHost("owner1:decider"))
    {
        public override Task OnInitialize() => Task.CompletedTask;

        public override async Task<AgentMessage> OnMessage(AgentMessage message)
        {
            var result = await (await GetDecisionClient("decision")).DecideAsync("state", Questions());
            var reply = message.Response();
            reply.Message = result["answers"]!["urgent"]!["noul"]!.ToJsonString();
            return reply;
        }
    }

    // ── Helpers ──

    private static ModelConfiguration Model(string provider, ModelAuthentication authentication, string? alias = null) => new()
    {
        Name = "m",
        Provider = provider,
        Uri = provider == "FoundryDecision" ? "https://foundry.test/providers/microsoft/v1" : "https://foundry.test",
        Model = "luna",
        ChatApi = "Responses",
        TimeoutSeconds = 10,
        Authentication = authentication,
        ApiKeyAlias = alias
    };

    private static JsonObject Questions() => new()
    {
        ["urgent"] = new JsonObject { ["type"] = "noul", ["instructions"] = "Is it urgent?" }
    };

    private static IConfiguration Settings(params (string Key, string? Value)[] values) => new ConfigurationBuilder()
        .AddInMemoryCollection(values.ToDictionary(v => v.Key, v => v.Value)).Build();

    private static FabrCoreChatClientService Service(Resolver resolver, TokenCredential credential) =>
        new(Settings(), NullLoggerFactory.Instance, resolver, new ModelCredentialProvider(_ => credential));

    private static AzureOpenAIClient CreateAzureClient(
        bool managed, Handler handler, TokenCredential credential, out ModelConfiguration model)
    {
        model = Model("Azure", managed ? ModelAuthentication.ManagedIdentity : ModelAuthentication.ApiKey);
        return Service(new Resolver(model), credential).CreateAzureClient(model, managed ? null : "provider-key",
            new AzureOpenAIClientOptions { Transport = new HttpClientPipelineTransport(new HttpClient(handler)) });
    }

    private static (FoundryDecisionClient Client, Handler Handler, List<TimeSpan> Waits) Decider(
        params Func<HttpRequestMessage, HttpResponseMessage>[] answers)
    {
        var handler = new Handler(answers);
        var waits = new List<TimeSpan>();
        var client = new FoundryDecisionClient(new HttpClient(handler), new Uri("https://foundry.test/systemone"),
            Model("FoundryDecision", ModelAuthentication.ManagedIdentity), (_, _) => ValueTask.CompletedTask,
            TimeSpan.FromSeconds(10), false, (wait, _) => { waits.Add(wait); return Task.CompletedTask; });
        return (client, handler, waits);
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage Status(int status, int? retryAfterSeconds = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status);
        if (retryAfterSeconds is { } seconds)
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        return response;
    }

    private sealed class Handler(params Func<HttpRequestMessage, HttpResponseMessage>[] answers) : HttpMessageHandler
    {
        public List<(AuthenticationHeaderValue? Authorization, string? ApiKey, long? ContentLength)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.Headers.Authorization,
                request.Headers.TryGetValues("api-key", out var keys) ? keys.Single() : null,
                request.Content?.Headers.ContentLength));
            return Task.FromResult(answers[Requests.Count - 1](request));
        }
    }

    private sealed class FakeCredential : TokenCredential
    {
        public int Requests { get; private set; }
        public string? LastScope { get; private set; }
        public TimeSpan Lifetime { get; set; } = TimeSpan.FromHours(1);

        public override AccessToken GetToken(TokenRequestContext context, CancellationToken ct)
        {
            Requests++;
            LastScope = context.Scopes.Single();
            return new AccessToken("token", DateTimeOffset.UtcNow + Lifetime);
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken ct) =>
            new(GetToken(context, ct));
    }

    private sealed class Resolver(ModelConfiguration model) : IFabrCoreModelConfigurationResolver
    {
        public int KeyRequests { get; private set; }

        public Task<ModelConfiguration> GetModelConfigurationAsync(string name, CancellationToken ct = default) =>
            Task.FromResult(model);

        public Task<string> GetApiKeyAsync(string alias, CancellationToken ct = default)
        {
            KeyRequests++;
            return Task.FromResult("provider-key");
        }
    }

    private sealed class LogCapture : ILoggerProvider, ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format) =>
            Lines.Enqueue(format(state, ex));
        public void Dispose() { }
    }
}
