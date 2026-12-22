---
name: fabrcore-plugins-tools
description: "Create FabrCore.Sdk plugins and standalone tools, use agent connections and Entra Agent ID, resolve settings and state, generate embeddings, and apply tool discovery metadata. Use for FabrCorePlugin, IFabrCorePlugin, ToolAlias, IAgentConnections, IEmbeddings and registry behavior."
allowed-tools: "Bash(dotnet:*) Bash(mkdir:*) Bash(ls:*) Bash(pwsh:*) Bash(powershell:*) Bash(git:*) Bash(dir:*)"
metadata:
  version: 2.0.0
---

# FabrCore Plugins and Standalone Tools

For Graph or another authenticated API, start with
[agent connections in tools](#agent-connections-in-tools).

For model-written C# with per-plugin NuGet packages, use
[fabrcore-scripting](../fabrcore-scripting/SKILL.md). It includes the reusable base
plugin pattern, complete code assets and the worker/deployment reference.

## Cloud discovery and diagnostic tool boundaries

The 2.0 administration catalog discovers installed agent types, model aliases,
plugins, tools, skills and extension schemas without returning credentials. Agent
building configures installed components; it does not compile or install assemblies.
Custom blueprint preview expanders must explicitly implement
`IBlueprintPreviewExpander` and perform no provisioning or tool execution.
Diagnostic admin agents exclude business plugins and MCP execution. Expose application
observations through the proxy's protected read-only snapshot hook; do not make an
ordinary business tool available merely because an operator requested diagnosis.


## FabrCore 2.0 baseline

General tools and plugins work without SQL on FabrCore.Sdk 2.0.0. The `FabrCorePlugin` base class and automatic connection binding require a newer build as described below. Integrated
Memory/GraphRAG plugins ship in Host and require SQL and explicit selection.

## When to Use a Plugin vs. a Standalone Tool

| Aspect | Plugin | Standalone Tool |
|--------|--------|-----------------|
| Implementation | Derive from `FabrCorePlugin` or implement `IFabrCorePlugin` | Static method |
| State | Holds injected services and settings | Stateless |
| Dependencies | Inherited properties or constructor injection | An `IAgentConnections` method parameter for authenticated calls |
| Lifecycle | Optional `OnInitializeAsync()` once per instance | No lifecycle |
| Discovery | `[PluginAlias("name")]` on class | `[ToolAlias("name")]` on static method |
| Registry Metadata | `[Description]`, `[FabrCoreCapabilities]`, `[FabrCoreNote]` on class | `[Description]`, `[FabrCoreCapabilities]`, `[FabrCoreNote]` on method |
| Use Cases | API integrations, DB access, HTTP clients, stateful workflows | String formatting, math, date/time, simple conversions |

## Agent connections in tools

**Check the host's SDK build.** SDK v2.2.4 lacks both `FabrCorePlugin` and
automatic binding. Use `IFabrCorePlugin` on that release and the
[agent-local fallback](../fabrcore-connections/references/integration.md#older-sdks-and-direct-registry-calls)
for authenticated calls.

**Plugin.** Derive from `FabrCorePlugin`. Inside the tool call
`using var graph = await Connections.GetHttpClientAsync("mail", "graph", ct);`.
The [Graph plugin](../fabrcore-connections/assets/GraphMailPlugin.cs) uses
`GetRequiredSetting("Mailbox")` to pin the mailbox in trusted agent settings.
Configure `"Plugins": ["mail"]`.

**Static tool.** Add an `IAgentConnections connections` parameter. Only the
business arguments appear in the model schema. Both styles use the agent's
normal `ResolveConfiguredToolsAsync()`.

```csharp
using System.ComponentModel;
using FabrCore.Connections;
using FabrCore.Sdk;

public static class GraphMailTools
{
    [ToolAlias("has-mail-since")]
    [Description("Check the approved inbox for mail since a given time.")]
    public static async Task<bool> HasMailSince(
        [Description("Start time including UTC offset")] DateTimeOffset since,
        IAgentConnections connections, CancellationToken ct)
    {
        const string mailbox = "user@test.com";
        using var graph = await connections.GetHttpClientAsync("$agent-identity", "graph", ct);
        var filter = Uri.EscapeDataString($"receivedDateTime ge {since.UtcDateTime:O}");
        var path = $"users/{Uri.EscapeDataString(mailbox)}/mailFolders/inbox/messages" +
                   $"?$filter={filter}&$select=id&$top=1";
        using var json = System.Text.Json.JsonDocument.Parse(await graph.GetStringAsync(path, ct));
        return json.RootElement.GetProperty("value").GetArrayLength() > 0;
    }
}
```

Configure `"Tools": ["has-mail-since"]` for the [static example](../fabrcore-connections/assets/GraphMailTools.cs).
Use `"$agent-identity"` for an admin-linked managed Entra identity. Use a named
alias such as `"mail"` for a profile bound through `Args["connections"]`.

Acquire and dispose the client inside each call. Never store connections in
static fields. Leave identity selection, authorization and token renewal to
the agent facade. See [profile, binding JSON and session changes](../fabrcore-connections/references/integration.md#connections-in-plugins-and-standalone-tools).

## Building a Plugin

Start with `FabrCorePlugin` from `FabrCore.Sdk`. Only public methods with
`[Description]` become tools. Keep the owning agent's identity, settings
and credentials out of the tool parameters.

### Naming Convention
- **Class name:** PascalCase ending in `Plugin` (e.g., `GitHubPlugin`)
- **Plugin alias:** kebab-case or PascalCase (e.g., `"github"`) — used in `[PluginAlias]` and `AgentConfiguration.Plugins`

### Plugin Template

```csharp
using System.ComponentModel;
using FabrCore.Sdk;

[PluginAlias("greeting")]
public sealed class GreetingPlugin : FabrCorePlugin
{
    [Description("Greet a person by name.")]
    public string Greet([Description("Person's name")] string name)
        => $"{GetSetting("Prefix", "Hello")}, {name}!";
}
```

No constructor or initialization override is required. For a plugin that needs
startup validation, add this optional hook inside the class.

```csharp
private string _mailbox = null!;

protected override Task OnInitializeAsync()
{
    _mailbox = GetRequiredSetting("Mailbox");
    return Task.CompletedTask;
}
```

### Plugin Lifecycle

1. **Discovery** — `FabrCoreRegistry` scans assemblies for `[PluginAlias]` at startup; `[FabrCoreCapabilities]` and `[FabrCoreNote]` metadata is included in the registry
2. **Resolution** — `ResolveConfiguredToolsAsync()` on a proxy instantiates plugins in an owned scope retained until proxy teardown.
   Internal agents use an owned scope as well. Direct registry callers can use
   `ResolveToolScopeAsync()` (requires every alias to resolve) and must dispose it.
   Raw `ResolveToolsAsync()` does not retain an owned disposal scope.
3. **Initialization** — The base class sets up the plugin and awaits `OnInitializeAsync()` before exposing any tools. Initialization failure disposes the failed instance.
4. **Tool Extraction** — Public methods, including inherited methods, with `[Description]` become `AITool` instances; method names and descriptions are included in the registry
5. **Disposal** — If plugin implements `IDisposable` or `IAsyncDisposable`, disposed on agent deactivation

### Registry Metadata Attributes

Decorate plugins and standalone tools with `[FabrCoreCapabilities]` and `[FabrCoreNote]` so the discovery registry exposes what they do. This metadata is returned by the `/fabrcoreapi/discovery` endpoint.

| Attribute | Targets | Multiplicity | Purpose |
|-----------|---------|-------------|---------|
| `[Description("...")]` | Class or Method | One | Short summary (from `System.ComponentModel`). On plugin classes it describes the plugin; on tool methods it describes the tool |
| `[FabrCoreCapabilities("...")]` | Class or Method | One | Describes what the plugin/tool provides in detail |
| `[FabrCoreNote("...")]` | Class or Method | Multiple | Usage instructions, prerequisites, or limitations |
| `[FabrCoreHidden]` | Class or Method | One | Hides the plugin/tool from the discovery endpoint (still usable, just not listed) |

**On a plugin class** (applies to the entire plugin):
```csharp
[PluginAlias("weather")]
[Description("Real-time weather data plugin")]
[FabrCoreCapabilities("Current conditions, forecasts, and severe weather alerts for any location.")]
[FabrCoreNote("Requires the weather connection on the host.")]
[FabrCoreNote("Rate limited to 60 requests per minute per agent.")]
public class WeatherPlugin : FabrCorePlugin { /* ... */ }
```

**On a standalone tool method:**
```csharp
[ToolAlias("format-currency")]
[Description("Formats a decimal as USD currency")]
[FabrCoreCapabilities("Currency formatting for US locale.")]
[FabrCoreNote("Only supports USD — do not use for international currencies.")]
public static string FormatCurrency([Description("Amount to format")] decimal amount) { /* ... */ }
```

These attributes are optional but strongly recommended for discoverable plugins and tools.

### Plugin Settings Convention

Set non-secret values in `AgentConfiguration.Args` under `alias:Key`.

```json
{
  "Plugins": ["greeting"],
  "Args": { "greeting:Prefix": "Welcome" }
}
```

| Inside the plugin | Result |
| --- | --- |
| `GetSetting("Prefix")` | Configured string or null |
| `GetSetting("Prefix", "Hello")` | Default if absent |
| `GetRequiredSetting("Prefix")` | Throws with the full key if absent or blank |

Use the alias as written in `Plugins` for the settings prefix. If a class has
several aliases, each instance reads the settings for the alias that resolved it.

### Agent services

From `OnInitializeAsync()` onward, `FabrCorePlugin` provides these protected members.

| Member | Use |
| --- | --- |
| `Connections` | Agent-bound authenticated clients. Acquire one per tool call. |
| `AgentHost` | Messaging, status and handles. `GetHandle()` returns the full handle, `GetUserHandle()` the principal and `GetAgentHandle()` the suffix. |
| `Config` | Owning agent's `AgentConfiguration` |
| `Logger` | Logger for the concrete plugin type |
| `Services` | Host dependencies such as `Services.GetRequiredService<IEmbeddings>()`. Import `Microsoft.Extensions.DependencyInjection`. |

The proxy supplies `AgentHost` and `Connections` on demand. A disabled broker
raises `feature-disabled` on connection use. Direct registry callers do not get
a proxy-bound facade automatically. The provider forwards other lookups to
the host without creating a new DI scope.

### Existing IFabrCorePlugin implementations

Existing plugins and plugins with another base class can keep
`IFabrCorePlugin.InitializeAsync(AgentConfiguration config, IServiceProvider serviceProvider)`.
For proxy-resolved plugins on the updated SDK, use
`serviceProvider.GetRequiredService<IAgentConnections>()` and
`config.GetPluginSetting("mail", "Mailbox")`. An `IAgentConnections` method
parameter works here too. To adopt the base class, move any custom setup to
`protected override Task OnInitializeAsync()` and remove the old initializer.

### Attested External Effects

Plugins and tools often call external APIs or update databases. SPIFFE/signing does not observe those side effects automatically. To make an external effect part of verifiable execution, use the `FabrCore.Sdk.VerifiableExecution` helper extensions around the actual DB/API/storage/library call.

```csharp
using FabrCore.Core.VerifiableExecution;
using FabrCore.Sdk.VerifiableExecution;
using Microsoft.Extensions.DependencyInjection;

private IVerifiableExecutionContext? _evidence;

protected override Task OnInitializeAsync()
{
    _evidence = Services.GetService<IVerifiableExecutionContext>();
    return Task.CompletedTask;
}

public async Task<string> UpdateOrder(string orderId, string status)
{
    var result = await _evidence.RecordDbEffectAsync(
        operation: "UpdateOrder",
        target: "Orders",
        subject: orderId,
        effect: () => UpdateDatabase(orderId, status),
        metadata: new Dictionary<string, string?>
        {
            ["db.system"] = "sqlserver",
            ["row_key_hash"] = VerifiableExecutionHash.HashText(orderId),
            ["status_hash"] = VerifiableExecutionHash.HashText(status)
        });

    return $"Updated {result.Value} row(s).";
}
```

The helper records success/failure metadata, duration, safe hashes, and rethrows business exceptions. Evidence recording itself is fail-open. Record hashes/redacted metadata, not secrets or raw customer values. For DB writes that must be audit-grade, prefer a transaction/outbox pattern so the business update and evidence marker commit together. See `fabrcore-spiffe -> external-effects.md`.

### Plugin with Inter-Agent Communication

```csharp
[PluginAlias("coordinator")]
public class CoordinatorPlugin : FabrCorePlugin
{
    [Description("Delegates a question to a specialist agent and returns their response.")]
    public async Task<string> AskSpecialist(
        [Description("The handle of the specialist agent")] string agentHandle,
        [Description("The question to ask")] string question)
    {
        var request = new AgentMessage { ToHandle = agentHandle, Message = question };
        var response = await AgentHost.SendAndReceiveMessage(request);
        return response.Message ?? "(no response)";
    }
}
```

### Plugin with Status Messages

Plugins can set the agent's heartbeat status message via `IFabrCoreAgentHost.SetStatusMessage()`. This controls the text shown to clients during long-running tool operations (instead of the default "Thinking.."):

```csharp
[PluginAlias("data-sync")]
public class DataSyncPlugin : FabrCorePlugin
{
    [Description("Sync data from the external API")]
    public async Task<string> SyncData([Description("The dataset to sync")] string dataset)
    {
        AgentHost.SetStatusMessage("Syncing data..");
        try
        {
            // ... long-running operation
            return "Sync complete";
        }
        finally
        {
            AgentHost.SetStatusMessage(null); // revert to default "Thinking.."
        }
    }
}
```

**Best practice:** Always reset the status message to `null` in a `finally` block so it reverts to the default even if the tool throws.

For explicit progress messages rather than heartbeat text, send an `AgentMessage` with `MessageType = SystemMessageTypes.Thinking` and `Kind = MessageKind.OneWay`. Consumers that receive full `AgentMessage` objects should use `message.IsSystemMessage` to recognize `_status`, `_thinking`, `_error`, and other underscore-prefixed control traffic; use `SystemMessageTypes.IsSystemMessage(messageType)` only when working with a raw type string or monitor snapshot.

### Plugin with Disposable Resources

```csharp
[PluginAlias("data-access")]
public sealed class DataAccessPlugin : FabrCorePlugin, IDisposable
{
    // An example of a plugin-owned resource for an unauthenticated endpoint.
    private readonly HttpClient _http = new();

    protected override Task OnInitializeAsync()
    {
        _http.BaseAddress = new Uri(GetRequiredSetting("BaseUrl"));
        return Task.CompletedTask;
    }

    [Description("Fetch the service status.")]
    public Task<string> FetchStatus(CancellationToken ct) => _http.GetStringAsync("status", ct);

    public void Dispose() => _http.Dispose();
}
```

Dispose only resources the plugin owns. For authenticated calls use
`Connections.GetHttpClientAsync` inside the method instead.

## Building a Standalone Tool

For simple, stateless operations that don't need initialization or state:

```csharp
using System.ComponentModel;
using FabrCore.Sdk;

public static class UtilityTools
{
    [ToolAlias("format-json")]
    [Description("Format a JSON string with proper indentation")]
    [FabrCoreCapabilities("JSON pretty-printing with standard indentation.")]
    public static string FormatJson(
        [Description("The raw JSON string to format")] string json)
    {
        var parsed = JsonDocument.Parse(json);
        return JsonSerializer.Serialize(parsed, new JsonSerializerOptions { WriteIndented = true });
    }

    [ToolAlias("timestamp")]
    [Description("Get the current UTC timestamp in ISO 8601 format")]
    [FabrCoreCapabilities("UTC timestamp generation in ISO 8601 format.")]
    public static string GetTimestamp()
    {
        return DateTimeOffset.UtcNow.ToString("o");
    }
}
```

### Standalone Tool Rules
- Must be `static` methods in a `static` class
- Decorated with `[ToolAlias("name")]` and `[Description("...")]`
- Auto-discovered from assemblies at startup
- Request `IAgentConnections` through a [method parameter](#agent-connections-in-tools).
  Use a plugin for `IFabrCoreAgentHost`, configuration or other injected services.

### Configuring Tools on Agents

```json
{
  "Plugins": ["my-plugin"],              // All tools from the plugin
  "Tools": ["format-json", "timestamp"]  // Specific standalone tools
}
```

## Tool Calling Patterns

### Three Ways to Add Tools

**1. Local tool methods** (defined in the agent class):
```csharp
public override async Task OnInitialize()
{
    var tools = new List<AITool>();
    tools.Add(AIFunctionFactory.Create(SearchDatabase));
    tools.Add(AIFunctionFactory.Create(SendEmail));
    var result = await CreateChatClientAgent("default",
        threadId: config.Handle ?? "default", tools: tools);
}

[Description("Searches the database for records matching the query.")]
private async Task<string> SearchDatabase(string query, int maxResults = 10)
{
    return $"Found {maxResults} results for '{query}'";
}
```

**2. Configured plugins and tools** (resolved from AgentConfiguration):
```csharp
var tools = await ResolveConfiguredToolsAsync();
// Optionally add local tools too
tools.Add(AIFunctionFactory.Create(MyLocalTool));
```

**3. MCP servers** (see fabrcore-mcp skill for details):
```csharp
var tools = await ResolveConfiguredToolsAsync(); // includes MCP tools
```

### Tools for private internal specialists

Do not pass `ResolveConfiguredToolsAsync()` to every internal `AIAgent`; that leaks the proxy's full
capability inventory into every role. Use `ResolveInternalAgentToolsAsync` with explicit plugin/tool/
MCP aliases and an `InternalAgentToolRisk` entry for every effective function name. Resolution is
fail-closed, rejects duplicate names and unsafe background risks, creates fresh plugin instances per
scope, and cleans disposable scoped resources up with the proxy. `ConcurrentReadOnly` and
`SerializedReadOnly` scopes accept only `Read` and `Compute`; approval-required effects stay on the
main orchestration path. See **fabrcore-agent → `references/internal-agent-composition.md`**.

## Writing Effective Tool Descriptions

The LLM relies on `[Description]` attributes to decide when to call tools:

```csharp
// GOOD — specific, explains when to use, describes parameters
[Description("Searches the product catalog by name or category. Returns up to 20 matching products with prices.")]
public async Task<string> SearchProducts(
    [Description("Search query — can be a product name, category, or keyword")] string query,
    [Description("Maximum number of results (1-50, default 20)")] int limit = 20)

// BAD — vague, unhelpful to the LLM
[Description("Search")]
public async Task<string> Search(string q, int n = 20)
```

**Rules for tool methods:**
- Use `[Description]` on both the method and each parameter
- Method name should be descriptive (the LLM sees it)
- Return `string` or `Task<string>` for simplicity
- Complex return types are JSON-serialized automatically
- Return error messages as strings rather than throwing exceptions

## Using IEmbeddings in Plugins

`IEmbeddings` (FabrCore.Sdk) is auto-registered by `AddFabrCoreServer()` and available via DI. It generates vector embeddings using the `"embeddings"` entry in the host's model configuration (`fabrcore.json`, or the cloud server when enabled).

```csharp
public interface IEmbeddings
{
    Task<Embedding<float>> GetEmbeddings(string text);
    Task<IReadOnlyList<Embedding<float>>> GetBatchEmbeddings(IReadOnlyList<string> texts);
}
```

**Example: Plugin that uses embeddings for semantic similarity:**
```csharp
[PluginAlias("semantic")]
public sealed class SemanticPlugin(IEmbeddings embeddings) : FabrCorePlugin
{
    [Description("Generate a vector embedding for the given text")]
    public async Task<string> Embed([Description("Text to embed")] string text)
    {
        var result = await embeddings.GetEmbeddings(text);
        return $"Generated {result.Vector.Length}-dimensional embedding";
    }
}
```

**Requires** a `"embeddings"` entry in the host's `ModelConfigurations` — `fabrcore.json` or cloud-server config (see fabrcore-server skill).

## Using Typed Entity Storage in Plugins

Plugins can use typed entity storage for small JSON-serializable app data that should outlive the current tool call, such as lookup caches, workflow checkpoints, shared system settings, or integration cursors.

```csharp
[PluginAlias("workflow")]
public sealed class WorkflowPlugin(IFabrCoreStorageProvider storage) : FabrCorePlugin
{
    [Description("Saves the current workflow checkpoint.")]
    public async Task<string> SaveCheckpoint(string workflowId, string status)
    {
        await storage.UpsertAsync("workflow-checkpoints", workflowId, new
        {
            Agent = AgentHost.GetHandle(),
            Status = status,
            UpdatedUtc = DateTime.UtcNow
        });

        return "Checkpoint saved.";
    }
}
```

Pitfalls:
- In Host DI, principal-handle-free `IFabrCoreStorageProvider` writes to the system partition. Use this for shared/system plugin data.
- For per-principal data, make principal handle partitioning explicit in a Host service or through the Storage HTTP API. Use `fabrcoreAgentHost.GetUserHandle()` as the principal handle when appropriate; the method name is legacy.
- Prefer `GetStateAsync`/`TryGetStateAsync`/`SetState` on the agent for private per-agent state; it is simpler and benefits from grain single-threaded execution. Use `TryGetStateAsync<T>` when a built-in or plugin-backed agent can reset or migrate stale private state after package updates.
- Typed storage is CRUD-only in v1. There is no query/list API, no partial update, and no optimistic concurrency token.
- Do not resolve Orleans `IGrainStorage` in plugin code. Keep Orleans storage details inside FabrCore.Host.

## Plugin Best Practices

1. **Clear descriptions** — Each tool method needs a `[Description]` telling the LLM when and how to use it
2. **Parameter descriptions** — Use `[Description]` on parameters for complex types
3. **Return strings** — The LLM receives the return value as text
4. **Error handling** — Return error messages as strings rather than throwing
5. **Stateful is OK** — Plugins can maintain state between calls within the same agent
6. **Disposable resources** — Implement `IAsyncDisposable` for cleanup
