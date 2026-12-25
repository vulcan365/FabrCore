---
name: fabrcore-server
description: "Configure FabrCore.Host 2.0 startup, standalone/SQL modes, model providers, cloud configuration, service registration, Host REST APIs, blueprints, typed storage and telemetry. Use for AddFabrCoreServer, FabrCoreServerOptions and deployment configuration; use fabrcore-releases for release migration."
allowed-tools: "Bash(dotnet:*) Bash(mkdir:*) Bash(ls:*) Bash(pwsh:*) Bash(powershell:*) Bash(git:*) Bash(dir:*)"
metadata:
  version: 2.0.0
---

# FabrCore Server Setup

## Optional connections and remote agents

For `AddFabrCoreConnections`, `MapFabrCoreConnections`, `AddFabrCoreRemoteAgents`,
protected credential persistence, and external-client consent, read
[fabrcore-connections](../fabrcore-connections/SKILL.md). These are explicit host
opt-ins, independent of SQL mode and inbound Copilot/A2A. Agent ID and encrypted
client handoffs have separate flags. FabrCore exposes API endpoints; client apps
own login/callback UI. Blueprints hold connection references, never credentials.

### Automatic credential protection

`AddFabrCoreServer` / `AddFabrCoreServices` register FabrCore credential protection
automatically. Leave `FabrCore:DataProtection:Mode` at its default `Auto`; application
code does not need `AddDataProtection`, `AddFabrCoreDataProtection`, or the legacy
`ProtectedKeyRingConfigured` flag for the built-in modes.

| Effective persistence | FabrCore behavior |
| --- | --- |
| Localhost with in-memory storage and no integrated SQL database | Singleton ephemeral keys; credentials and keys are lost on restart; no certificate needed |
| `ConnectionStrings:FabrCore` (or the configured database alias) | Shared encrypted keys in the operational database, including when clustering explicitly remains `Localhost` |
| Orleans-only `SqlServer` | Shared encrypted keys in `StorageConnectionString`, falling back to `ConnectionString` |
| Azure/custom durable storage without SQL | Configure a custom shared protection provider |

SQL registration, repository selection, and key-table initialization are automatic.
When enabling a credential consumer such as connections, supply
`FabrCore:DataProtection:CertificatePath` and, if needed, `CertificatePassword`
through host secrets. Every silo needs the same decryption certificate/private key
and stable application identity. FabrCore does not generate a deployment certificate.
Protection is activated lazily; unused credential protection does not require a
certificate. SQL failures never fall back to ephemeral keys.

This provider is separate from application authentication-cookie protection.
Preserve custom encrypted providers and key-ring identity during migration. See
[certificate setup, rotation, and manual schema](../fabrcore-connections/references/integration.md#host-setup).

## Cloud management in the 2.0 release

FabrCore 2.0 includes vendor-neutral administration under `/fabrcoreapi/admin/v1`:
principal discovery, conditional ACL/blueprint CRUD, installed capability discovery,
agent building/lifecycle/state/thread management, pollable operation receipts,
isolated admin conversations and retained monitoring/evidence queries. Insights is
Vulcan365's cloud server; third-party implementations use the same public contract.
Read [the cloud administration skill](../fabrcore-cloud-administration/SKILL.md) for
the complete protocol and SDK example. Legacy APIs remain available; discover
capabilities before selecting a workflow. Outbound HTTP long polling remains the
cloud transport, with no WebSocket or diagnostic token stream requirement.

Configure `FabrCore:Administration:Model` for a diagnostic model override and
`TimeoutSeconds` for its default 120-second deadline. SQL mode alone does not turn
on monitoring: opt in with `FabrCore:Monitoring:Provider=sql`. Its bounded queue
defaults to 10,000 records/64 MiB, 250-record batches and one-second flushes, with
seven-day retention. Recording does not await SQL; drops and failures appear in
health. Provision the monitoring migration in manual-schema mode. Existing audit
configuration and APIs remain unchanged.


## FabrCore 2.0 baseline

FabrCore.Host 2.0.0 includes SQL Server, Memory and GraphRAG. Without a database the default is a trusted standalone workspace with in-memory runtime state; ConnectionStrings:FabrCore enables SQL defaults, relational ACL, knowledge services and durable operational stores. Call AddFabrCoreServer once, remove old manual knowledge registrations, and migrate ACL seeds through fabrcore-releases before cutover.

The FabrCore server hosts the Orleans silo, REST API, and WebSocket endpoints.

## Database mode configuration

Supply `ConnectionStrings:FabrCore` through secrets to enable SQL Orleans defaults, enforced
ACL, Memory, GraphRAG and operational stores. The feature database must exist and support
SQL Server 2025/Azure SQL graph/vector schemas. Configure `default` chat and 1536-dimensional
`embeddings` models. Startup checks aliases/credentials without paid inference.

Under `FabrCore:Database`, `ConnectionStringName` defaults to `FabrCore`; optional
`MemoryConnectionStringName`, `GraphRagConnectionStringName`, `AclConnectionStringName`, and
`OperationsConnectionStringName` preserve split databases. `AutoInitialize=false` validates
pre-provisioned schemas. Failed SQL configuration/schema initialization never falls back to
standalone. Mode changes require restart. Explicit Orleans provider/configuration wins over
the SQL defaults, so review any old `ClusteringMode: Localhost` setting.

A host deployed with its own database sets `FabrCore__HostDatabase__Default` in its environment instead.
It is read before anything else, cloud settings included, and covers Orleans membership and state,
ACL, Memory, GraphRAG and operations. `Membership`, `State`, `Acl`, `Memory`, `GraphRag` and
`Operations` override one feature each. A cloud server can't set the section, and the runtime report
shows the keys it covers with source `host`. See docs/database-modes.md, "The host's own database".

Memory options bind from `FabrCore:Memory`; the extraction alias uses
`FabrCore:GraphRag:ExtractionModelName`. GraphRAG ingestion tuning is an implementation exception:
it still binds from top-level `GraphRag:Ingestion`. Do not relocate these keys blindly.

SQL audit/evidence/A2A snapshots use `fabrOps`; ordinary monitoring remains separately configured.
Evidence signing is opt-in. ACL entities live in `acl`, not Orleans storage. Normal startup
rejects ACL seeds/rules; use [release migration](../fabrcore-releases/SKILL.md).

## Minimal Server

```csharp
// Program.cs
using FabrCore.Host;

var builder = WebApplication.CreateBuilder(args);

builder.AddFabrCoreServer();

var app = builder.Build();
app.UseFabrCoreServer();
app.Run();
```

## Server Project File

```xml
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="FabrCore.Host" Version="2.0.0" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="..\MyProject.Agents\MyProject.Agents.csproj" />
  </ItemGroup>
</Project>
```

## FabrCoreServerOptions

The application assembly and referenced project/package dependencies that use FabrCore are loaded
and scanned automatically, so normal agents, plugins, and tools require no assembly configuration.
`AdditionalAssemblies` is an optional escape hatch for dynamically selected packages or other
assemblies absent from the application's dependency graph:

```csharp
builder.AddFabrCoreServer(new FabrCoreServerOptions
{
    AdditionalAssemblies = [typeof(DynamicAgentPackage.Marker).Assembly]
});
```

`RegistryAssemblies` is an optional exact allowlist for `[AgentAlias]`, `[PluginAlias]`, and
`[ToolAlias]` discovery and runtime tool resolution. When it is null, FabrCore scans all loaded
assemblies, including the application assembly, its referenced FabrCore dependencies, and
`AdditionalAssemblies`. Use an explicit scope
only when the host needs a strict discovery boundary; an empty list intentionally creates an empty
registry. Registry metadata attributes (`[Description]`, `[FabrCoreCapabilities]`,
`[FabrCoreNote]`) are read from the selected assemblies and surfaced in the discovery endpoint.
Types decorated with `[FabrCoreHidden]` are excluded from discovery but remain usable.

### Custom Providers

```csharp
builder.AddFabrCoreServer(new FabrCoreServerOptions()
.UseAgentManagementProvider<SqlAgentManagementProvider>()
.UseAclEvaluator<MyAclEvaluator>()      // custom access-control decisions (see fabrcore-acl)
.UseAuditProvider<MySiemAuditProvider>());  // durable security audit sink (see fabrcore-acl)
```

### Verifiable Execution Providers

Verifiable execution is off by default. Enable it when a host needs signed/tamper-evident evidence for messages, events, LLM calls, and plugin/tool side effects. SPIFFE is optional; the core feature is provider-neutral signing and evidence storage.

```csharp
builder.AddFabrCoreServer(new FabrCoreServerOptions()
.UseVerifiableExecution()
.UseLocalCertificateVerifiableExecutionSigner());
```

Production hosts should usually add a durable store and customer-managed signer:

```csharp
builder.AddFabrCoreServer(new FabrCoreServerOptions()
.UseVerifiableExecution(v =>
{
    v.RequireSignerForTrustedExecution = true;
    v.CapturePayloadBytes = false;
    v.FailOnVerificationError = true;
})
.UseVerifiableExecutionStore<SqlVerifiableExecutionStore>()
.UseVerifiableExecutionSigner<MyKmsOrCertificateSigner>());
```

For full model, setup, SPIFFE/SVID, cross-cluster trust, SQL schema, and pitfalls, use the `fabrcore-spiffe` skill.

### Custom TimeProvider for Orleans

Use `FabrCoreServerOptions.UseTimeProvider(...)` when a host needs Orleans scheduling, timers, and reminders to run against a custom clock. This is useful for demos and tests that need to fast-forward reminder due times.

```csharp
var demoClock = new DemoTimeProvider();

builder.AddFabrCoreServer(new FabrCoreServerOptions()
.UseTimeProvider(demoClock));
```

You can also let DI create the provider:

```csharp
builder.AddFabrCoreServer(new FabrCoreServerOptions()
.UseTimeProvider<DemoTimeProvider>());
```

Registration precedence:
- `UseTimeProvider(...)` wins over any existing `TimeProvider` registration.
- If no option is supplied, an app-level `TimeProvider` already registered in `builder.Services` is preserved.
- If neither exists, FabrCore registers `TimeProvider.System`.

For instance-based registration, FabrCore registers both `TimeProvider` and the concrete provider type, so a demo API can resolve `DemoTimeProvider` directly. The custom provider is intended for Orleans runtime scheduling only; FabrCore.Host timestamps, file TTLs, health timestamps, diagnostics timestamps, and registry cleanup still use real UTC time.

## What AddFabrCoreServer Configures

1. **Orleans Silo** — Clustering, persistence, reminders, streaming, and registered `TimeProvider` based on `OrleansClusterOptions`
2. **Services** — `FabrCoreChatClientService`, `FabrCoreToolRegistry`, `FabrCoreRegistry`, `FabrCoreAgentService`, `IAgentManagementProvider`, `IAclEvaluator`, `IAuditProvider`
3. **Typed Entity Storage** — `IFabrCoreStorageProvider` backed by the configured Orleans storage provider
4. **Verifiable Execution Services** — `IVerifiableExecutionStore`, `IVerifiableExecutionSigner`, `IVerifiableExecutionVerifier`, `IVerifiableExecutionContext`, and SDK helper support for external effects (disabled/no-op unless enabled)
5. **Background Services** — `AgentRegistryCleanupService`, `FileCleanupService`
6. **Assembly Discovery** — Scans the exact `RegistryAssemblies` allowlist when supplied; otherwise uses legacy process-wide discovery
7. **ACL & Security Audit** — Binds `FabrCore:Acl` and `FabrCore:Audit` from `IConfiguration` (normally `appsettings.json`), registers the ACL evaluator/enforcer, SQL relational ACL and durable audit in database mode (standalone uses trusted ACL bypass and memory audit) (see fabrcore-acl)

## What UseFabrCoreServer Configures

1. **REST API** — Maps controllers at `/fabrcoreapi/`
2. **WebSocket** — Enables WebSocket middleware at `/ws`
3. **CORS** — Configures cross-origin policies

### Hosting FabrCore inside an interactive web app

When the same app serves a UI (Blazor, MVC, Razor Pages), its UI-facing middleware will reshape
FabrCore's machine-facing responses unless you scope it. Two traps, both of which turn a correct
response into a misleading one and cost real debugging time:

| Middleware | What it does to `/fabrcoreapi`, `/a2a`, `/ws` |
| --- | --- |
| A global authorization `FallbackPolicy` + `MapRazorComponents` | Blazor's catch-all matches every unmatched path and carries no authorization metadata, so the fallback policy applies. Unmatched paths answer **302 to a sign-in page** instead of 404. A client probing for a resource follows the redirect, parses an HTML login form, and reports that the resource does not exist |
| `UseStatusCodePagesWithReExecute("/not-found")` | A 401 gets re-executed as a POST into a Razor component, where antiforgery rejects the body. The caller receives **400 HTML** instead of 401 JSON |

Keep both off the machine-facing routes:

```csharp
app.UseWhen(
    context => !context.Request.Path.StartsWithSegments("/fabrcoreapi")
        && !context.Request.Path.StartsWithSegments("/a2a")
        && !context.Request.Path.StartsWithSegments("/.well-known"),
    branch => branch.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true));
```

Diagnosing these from the client is close to impossible, because the correctly spelled path keeps
answering 200 the whole time. Check what your app returns for an **unmatched** path under each
FabrCore prefix - a bare 404 is what you want.

## appsettings.json — FabrCore Runtime Configuration

All FabrCore-owned runtime configuration belongs under the single `FabrCore` root. A root-level
`Orleans`, `FileStorage`, `Acl`, or `FabrCoreHostUrl` key is legacy and does not bind. Use normal
.NET configuration layering for environment overrides; for example,
`FabrCore__Host__WebSocketPath=/agent-ws` maps to `FabrCore:Host:WebSocketPath`.

The following tree defines the runtime branches used by `FabrCore.Host` and the SDK services it
registers. Values shown are defaults or safe disabled examples; omit branches whose defaults are
sufficient:

```json
{
  "FabrCore": {
    "HostUrl": "http://localhost:5000",
    "EmitAttributionHeaders": false,
    "Storage": {
      "UserHandle": null
    },
    "Host": {
      "WebSocketPath": "/ws",
      "MaxIncomingMessageBytes": 1048576,
      "OutboundQueueCapacity": 256,
      "WebSocketKeepAliveInterval": "00:02:00",
      "AllowedWebSocketOrigins": ["https://app.example.com"],
      "GatewayDiscovery": {
        "RefreshPeriod": "00:00:30",
        "AdvertisedGateways": [],
        "RequireOrleansTls": false
      }
    },
    "WebSocket": {
      "TicketLifetime": "00:00:30",
      "TicketRegistryShards": 32,
      "MaxConcurrentRequests": 8,
      "RequestTimeout": "00:05:00",
      "DeliveryRetention": "1.00:00:00",
      "MaxDeliveriesPerPrincipal": 10000,
      "MaxClientsPerPrincipal": 16,
      "InactiveClientExpiration": "1.00:00:00",
      "AllowDevelopmentPrincipalSelection": false
    },
    "Orleans": {
      "ClusterId": "fabrcore-cluster",
      "ServiceId": "fabrcore-service",
      "ClusteringMode": "Localhost",
      "ConnectionString": null,
      "StorageConnectionString": null,
      "AutoInitDatabase": true,
      "AzureStorage": {
        "GrainStorage": "Blob",
        "ContainerName": "fabrcore-grainstate",
        "Streams": "AzureQueue",
        "StreamQueueCount": 8
      }
    },
    "FileStorage": {
      "StoragePath": "c:\\temp\\fabrcorefiles",
      "DefaultTtlSeconds": 300,
      "CleanupIntervalMinutes": 1
    },
    "AgentGrain": {
      "HeartbeatInterval": "00:00:03",
      "LatencyReservoirCapacity": 256
    },
    "PrincipalGrain": {
      "PendingMessageMaxAge": "01:00:00"
    },
    "PrincipalContext": {
      "MaxEntries": 64,
      "MaxKeyLength": 128,
      "MaxValueBytes": 131072,
      "MaxTotalBytes": 262144
    },
    "PrincipalDelivery": {
      "LeaseDuration": "00:02:00",
      "RecoveryReminderPeriod": "00:01:00",
      "MaxDeliveryAge": "1.00:00:00",
      "DeadLetterRetention": "7.00:00:00",
      "MaxDeadLetters": 100
    },
    "Acl": {
      "SystemPrincipal": "system",
      "Mode": "Enforce",
      "AllPrincipalsGroupId": "all-principals",
      "AllAgentsGroupId": "all-agents",
      "CacheTtlSeconds": 30,
      "SeedDefaultSystemAgentAccess": true
    },
    "Audit": {
      "DefaultLevel": "Failures",
      "Categories": {
        "AclManagement": "All",
        "BoundaryCrossing": "All",
        "Bootstrap": "All",
        "RemoteAdministration": "All"
      },
      "MaxBufferedEvents": 10000
    },
    "AdminAuthentication": {
      "ApiKey": null,
      "PrincipalId": "cluster-admin"
    },
    "CloudServer": {
      "Enabled": false,
      "Url": "https://cloud.example.com",
      "ApiKey": null,
      "ClusterId": null,
      "Environment": null,
      "RefreshInterval": "00:05:00",
      "RequestTimeout": "00:00:30",
      "CacheLastKnownGood": true,
      "CacheFilePath": null,
      "StartupFailureBehavior": "Fail",
      "Heartbeat": {
        "Enabled": true,
        "Interval": "00:01:00"
      },
      "Settings": {
        "Enabled": true
      }
    },
    "RemoteAdministration": {
      "Enabled": false,
      "PollWait": "00:00:20",
      "MaxBodyBytes": 4194304
    },
    "ModelPricing": {
      "model-name": {
        "InputPer1K": 0.0,
        "OutputPer1K": 0.0,
        "CachedInputPer1K": 0.0,
        "ReasoningPer1K": 0.0
      }
    }
  }
}
```

Configuration ownership:

- `FabrCore:HostUrl` is the HTTP base URL used by FabrCore clients and as the only Cloud Server
  remote-administration target. When remote administration is enabled, it must be an absolute
  HTTP(S) URL reachable from the host process. It is not the ASP.NET Core listen address.
- `FabrCore:CloudServer:Settings:Enabled` (default true, and a no-op unless
  `FabrCore:CloudServer:Enabled` is also true) lets the cloud server manage application settings,
  not just model configuration. The envelope's flat `settings` map is layered into the host's
  `IConfiguration` with the precedence
  `appsettings < cloud < environment variables < command line`, so central configuration beats a
  stale file on the box while an operator keeps a local override that does not require reaching the
  server. Settings are fetched once during host construction so Orleans clustering and connection
  strings are in place before they are read; that fetch is best-effort and never decides startup
  failure on its own. Set it to false to keep all application settings local while still pulling
  model configuration from the cloud.

  Three areas can never be set remotely, whatever a server sends: `FabrCore:CloudServer` and
  `FabrCore:RemoteAdministration` (which own enrollment and the remote recovery path) and
  `FabrCore:HostUrl` (the connect channel's local dispatch target). Refusals are logged by key.

  Most options are captured once at startup, so a later cloud change to them cannot take effect in
  the running process. The host keeps serving the startup value and reports the key in the
  heartbeat's `pendingRestartSettings`; it never restarts itself. `GET
  /fabrcoreapi/admin/v1/settings/catalog` returns which keys apply live versus needing a restart,
  where each effective value came from, and what is currently pending — with secret values redacted.
- `FabrCore:RemoteAdministration:Enabled` is the remote-administration gate and requires
  `FabrCore:CloudServer:Enabled` to be true. The dispatcher uses `FabrCore:CloudServer:ApiKey`
  for its local Host admin requests, and the `FabrCoreAdmin` policy accepts that key. There is
  no separate remote-admin key or remote-admin-without-Cloud-Server state.
- `FabrCore:RemoteAdministration:PollWait` is the *requested* connect long-poll duration. Protocol
  v2 constrains the effective server wait to 1-25 seconds (20 seconds by default), and the host adds
  a 10-second transport buffer on top for its per-attempt timeout. The connect channel uses a
  dedicated transport so app-wide `HttpClient` resilience defaults (notably Aspire's 10-second
  attempt timeout) cannot cut the poll short; a `204` after the wait is a normal empty queue, not a
  failure. See `docs/cloud-server-protocol.md` for the retry rules and the shorter-`PollWait`
  workaround for hosts built on the initial v2 implementation.
- `FabrCore:AdminAuthentication:ApiKey` authenticates direct non-cloud callers of privileged
  Host APIs, including remote model-configuration and API-key lookup. Separate SDK processes
  must configure the same value so `FabrCoreHostApiClient` can send it as a Bearer credential.
- `FabrCore:LogModelMessageContent` lets the Azure chat client write prompts and replies to the log at Debug level.
  It is off by default; use it only in development.
- `FabrCore:EmitAttributionHeaders` opts OpenAI-compatible LLM requests into per-agent attribution
  headers. Leave it false unless the endpoint is trusted to receive agent and trace metadata.
- `FabrCore:Storage:UserHandle` is an optional default principal handle for the SDK storage-provider
  convenience methods. Prefer methods that take an explicit principal handle when a process serves
  more than one principal.
- `FabrCore:Host:GatewayDiscovery:RequireOrleansTls` defaults to false in Development and true
  outside Development before configuration overrides are applied.
- `FabrCore:ModelPricing` is keyed by provider-returned model name. Unknown models produce an
  unknown cost rather than zero; replace or remove the placeholder entry above.
- Put secrets such as admin, cloud-server, and provider keys in user secrets, environment
  variables, or a secret manager rather than committed appsettings files.
- Use `fabrcore-orleans`, `fabrcore-acl`, and `fabrcore-principal-delivery` for branch-specific
  behavior and production guidance.

## fabrcore.json — LLM Provider Configuration

Place `fabrcore.json` in the server project root. **Add to .gitignore** (contains API keys).
It is read by FabrCore's local model configuration store, not added to the application's general
`IConfiguration`. Keep host runtime settings in `appsettings.json`.

External channels are the exception: the A2A endpoints and `AddMicrosoft365Copilot` own their own
top-level sections in this file (`A2A`, `Microsoft365Copilot`) and add `fabrcore.json` to
`IConfiguration` themselves when their section is not already present. See **External Channels**
below.

### Complete Schema

```json
{
  "ModelConfigurations": [
    {
      "Name": "string",              // Required: unique model name
      "Provider": "string",          // Required: OpenAI | Azure | FoundryDecision | OpenRouter | Grok | Gemini
      "Uri": "string",               // Required for Azure, optional for others
      "Model": "string",             // Required: model identifier
      "ApiKeyAlias": "string",       // Required with ApiKey: references an entry in ApiKeys
      "Authentication": "ApiKey",    // Optional: ApiKey (default) | ManagedIdentity (Azure and FoundryDecision only)
      "ManagedIdentityClientId": "string", // Optional: the user-assigned identity to use with ManagedIdentity
      "TimeoutSeconds": 120,         // Optional: HTTP timeout (default 120)
      "MaxOutputTokens": 16384,      // Optional: cap sent on every request; unset sends no cap
      "ReasoningEffort": "none",    // Optional: none | low | medium | high | xhigh
      "ChatApi": "Responses",       // Optional: ChatCompletions (default) | Responses
      "ContextWindowTokens": 128000, // Optional: total context window — the compaction ladder anchor, required for context compaction
      "ContextWorkingSetTokens": 64000, // Optional: smaller input budget, capped by window minus output
      "ContextCompactionEnabled": true,   // Optional: layer 1, in-run context compaction (default true)
      "ContextEvictThreshold": 0.5,       // Optional: bound older tool results at this fraction of input budget
      "ContextTruncateThreshold": 0.8,    // Optional: tighten older tool excerpts at this fraction of input budget
      "CompactionEnabled": true,     // Optional: layer 2, history compaction (default true)
      "CompactionKeepLastN": 20,     // Optional: messages to keep when rewriting the thread (default 20)
      // CompactionThreshold: omit for 70% of usable input working set, otherwise 75% fallback
      "CompactionStaleAfterMinutes": 60, // Optional: preflight-compact a dormant over-threshold thread
      "PerTurnMaxInputTokens": 120000, // Optional: cumulative input budget per agent turn
      "MaxPromptInputTokens": 128000,  // Optional: hard ceiling for one prompt
      "RunawayBudgetBehavior": "StopWithDiagnostic"
    }
  ],
  "ApiKeys": [
    {
      "Alias": "string",             // Required: unique key alias
      "Value": "string"              // Required: the actual API key
    }
  ]
}
```

### Supported Providers

| Provider | Uri Required | Notes |
|----------|-------------|-------|
| `OpenAI` | No | Uses default OpenAI endpoint |
| `Azure` | Yes | Azure OpenAI resource URL. Can sign in with a [managed identity](#azure-without-api-keys) |
| `FoundryDecision` | Yes | Resource URL followed by `/providers/microsoft/v1`. Used through `GetDecisionClient`; can sign in with a managed identity |
| `OpenRouter` | No | Uses OpenRouter endpoint |
| `Grok` | No | xAI Grok models |
| `Gemini` | No | Google Gemini models |

Any OpenAI-compatible endpoint can be used by setting `Provider: "OpenAI"` and a custom `Uri`.

`MaxOutputTokens` and `ReasoningEffort` are model-level defaults for every chat client resolved by configuration name, including direct tool-free `IChatClient.GetResponseAsync` calls. Explicit per-call `ChatOptions` values take precedence. Leave `MaxOutputTokens` unset to send no output cap; context compaction then derives its output reserve from `ContextWindowTokens`, which is the only value it requires.

`ChatApi` selects the provider API that chat clients for the model call. The default, `ChatCompletions`, calls `/chat/completions`. `Responses` calls `/responses` and sends `ReasoningEffort` as `reasoning.effort`; use it for models that accept function tools together with reasoning only on the Responses API. Responses calls are stateless: FabrCore sends `store: false`, keeps the conversation in its own history, and passes encrypted reasoning items back to the provider between tool-call turns, so a proxy in front of the provider needs no response state. The endpoint in `Uri` must serve `/responses`. Embeddings and audio clients are unaffected.

### OpenAI Configuration

```json
{
  "ModelConfigurations": [
    {
      "Name": "default",
      "Provider": "OpenAI",
      "Model": "gpt-4o",
      "ApiKeyAlias": "openai-key",
      "TimeoutSeconds": 120,
      "MaxOutputTokens": 16384,
      "ReasoningEffort": "none",
      "ContextWindowTokens": 128000
    }
  ],
  "ApiKeys": [
    { "Alias": "openai-key", "Value": "sk-..." }
  ]
}
```

### Azure OpenAI Configuration

```json
{
  "ModelConfigurations": [
    {
      "Name": "default",
      "Provider": "Azure",
      "Uri": "https://your-resource.openai.azure.com/",
      "Model": "gpt-4o",
      "ApiKeyAlias": "azure-key"
    }
  ],
  "ApiKeys": [
    { "Alias": "azure-key", "Value": "your-key-here" }
  ]
}
```

### Azure without API keys

`Authentication: "ManagedIdentity"` signs in with the host's Azure identity. It works with the `Azure` and
`FoundryDecision` providers, and `ApiKeyAlias` must be left out:

```json
{
  "ModelConfigurations": [
    { "Name": "default", "Provider": "Azure", "Uri": "https://your-resource.cognitiveservices.azure.com/openai/v1",
      "Model": "your-chat-deployment", "ChatApi": "Responses", "Authentication": "ManagedIdentity" },
    { "Name": "embeddings", "Provider": "Azure", "Uri": "https://your-resource.cognitiveservices.azure.com",
      "Model": "your-embedding-deployment", "Authentication": "ManagedIdentity" },
    { "Name": "decision", "Provider": "FoundryDecision", "TimeoutSeconds": 10,
      "Uri": "https://your-resource.cognitiveservices.azure.com/providers/microsoft/v1",
      "Model": "your-decision-deployment", "Authentication": "ManagedIdentity" }
  ]
}
```

- With `ChatApi: "Responses"` the Azure `Uri` ends in `/openai/v1`. Embeddings use the resource address alone.
- Give the identity the `Cognitive Services User` role on the resource.
- Set `ManagedIdentityClientId`, or the `AZURE_CLIENT_ID` environment variable, for a user-assigned identity. With neither, the system-assigned identity is used.
- The host gets a token at startup, without calling a model. It refuses to start when it can't, and never falls back to a key.
- On a developer PC, set `ASPNETCORE_ENVIRONMENT` to `Development` and sign in with `az login`, Visual Studio or `azd`.

### Multiple Models

```json
{
  "ModelConfigurations": [
    {
      "Name": "default",
      "Provider": "OpenAI",
      "Model": "gpt-4o",
      "ApiKeyAlias": "openai"
    },
    {
      "Name": "fast",
      "Provider": "OpenAI",
      "Model": "gpt-4o-mini",
      "ApiKeyAlias": "openai",
      "ContextWindowTokens": 128000,
      "MaxOutputTokens": 16384,
      "CompactionKeepLastN": 10,
      "CompactionThreshold": 0.8
    },
    {
      "Name": "reasoning",
      "Provider": "OpenAI",
      "Model": "o1",
      "ApiKeyAlias": "openai",
      "TimeoutSeconds": 300,
      "CompactionEnabled": false
    }
  ]
}
```

Agents reference models by name: `config.Models = "default"`.

### Embeddings Model

The `IEmbeddings` service (auto-registered by `AddFabrCoreServer()`) looks up a model named `"embeddings"` in `fabrcore.json`. Add this entry to enable embedding generation for agents and the `/fabrcoreapi/embeddings` API:

```json
{
  "ModelConfigurations": [
    {
      "Name": "embeddings",
      "Provider": "OpenAI",
      "Model": "text-embedding-3-small",
      "ApiKeyAlias": "openai"
    }
  ]
}
```

Supported providers for embeddings: `OpenAI`, `Azure`, `OpenRouter`, `Gemini`. Grok does not support embeddings.

## System Agents

System agents are shared agents under principal handle `"system"` that multiple authenticated identities can access. Create them server-side using `IFabrCoreAgentService`:

```csharp
public class MyStartupService : IHostedService
{
    private readonly IFabrCoreAgentService _agentService;

    public MyStartupService(IFabrCoreAgentService agentService)
    {
        _agentService = agentService;
    }

    public async Task StartAsync(CancellationToken ct)
    {
        await _agentService.ConfigureSystemAgentAsync(new AgentConfiguration
        {
            Handle = "automation_agent-123",
            AgentType = "automation-agent",
            SystemPrompt = "You are an automation assistant.",
            Models = "default"
        });
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
```

The agent grain key becomes `"system:{config.Handle}"`, and the system principal grain tracks it under the `"system"` principal handle. Any allowed caller can message it (ACL permitting) using the full handle `"system:automation_agent-123"`.

## External Channels

Beyond `/fabrcoreapi/` and `/ws`, a host can expose agents over protocols external systems speak.
Each is configured from its own top-level section of `fabrcore.json` and each is inert until
configured.

| Channel | How it is enabled | Config section | Mounts | Skill |
|---------|-------------------|----------------|--------|-------|
| Agent2Agent (A2A) | Built in — set `A2A:Enabled` | `A2A` | `/a2a/*`, `/.well-known/agent-card.json`, `/.well-known/agent.json` | fabrcore-a2a |
| `FabrCore.Services.Microsoft365Copilot` | Package + `AddMicrosoft365Copilot()` / `UseMicrosoft365Copilot()` | `Microsoft365Copilot` | `/api/messages`, `/m365copilot/*`, `/manifests/*` | fabrcore-microsoft365copilot |

A2A ships in `FabrCore.Host`: `AddFabrCoreServer` registers it and `UseFabrCoreServer` maps it,
both gated on `A2A:Enabled`, so turning it on is a configuration change and nothing else. Use
`FabrCoreServerOptions.ConfigureA2A` for code-level settings. It publishes agents from the same
registry that backs `/fabrcoreapi/discovery`, so `"Discovery": { "AgentTypes": "Described" }`
exposes the whole fleet without naming any agent — and `[FabrCoreHidden]` keeps a type out of both
at once.

The Copilot channel is a separate package because it pulls in the Microsoft 365 Agents SDK:

```csharp
builder.AddFabrCoreServer();          // A2A included
builder.AddMicrosoft365Copilot();     // package addon

var app = builder.Build();
app.UseFabrCoreServer();              // A2A routes mapped here
app.UseMicrosoft365Copilot();
```

Both run side by side: the Copilot channel is how a *person* chats with your agent in Microsoft
365 Copilot or Teams; A2A is how *another agent* — Copilot Studio's orchestrator included — calls
it as a connected agent.

**These routes live outside `/fabrcoreapi/` and do not use the `x-user-handle` header.** Each
authenticates its own callers and maps them to a FabrCore principal itself, so a reverse proxy that
only forwards `/fabrcoreapi/` and `/ws` will not reach them. A2A in particular is meant to be
publicly reachable, and its `A2A:Enabled` flag defaults to `false` for that reason.

## REST API Endpoints

Base path: `/fabrcoreapi/`. All agent-scoped endpoints require the `x-user-handle` header to identify the caller principal.

Compatibility naming: several REST and SDK surfaces still use `user`/`users` in the route, header, or parameter name. On those HTTP/SDK surfaces, treat `x-user-handle`, `x-fabrcore-userhandle`, `userhandle`, and diagnostics `users` routes as compatibility names for **principal** handles/entries. WebSocket v2 does not use these identity selectors.

> **Typed C# client:** `IFabrCoreHostApiClient` in `FabrCore.Sdk` wraps the common endpoint groups below (Agent, Storage, Harness Skills, Discovery, Embeddings, File, ModelConfig, Diagnostics). Most agent-scoped methods take a fully-qualified `"principalHandle:agentHandle"` handle and the client extracts the principal handle into the `x-user-handle` header automatically. Blueprint ensure, storage, and Harness Skill administration methods take an explicit principal handle. If a newly added endpoint is not yet surfaced by the typed client, call its REST route directly.

## Blueprint Provisioning

Apply a Blueprint from application-owned provisioning code (for example, first sign-in, tenant creation, or workspace bootstrap). `AddFabrCoreServer` and `UseFabrCoreServer` do **not** discover, store, or automatically apply Blueprints for every principal at Host startup. A Blueprint is a request-time manifest, not a continuous reconciliation service.

Use `assets/agent-blueprint.json` as a copyable HTTP-body template. For the lifecycle rules, SDK bootstrap example, response handling, and upgrade behavior, read `references/blueprints.md` before implementing Blueprint provisioning.

---

### Agent API (`/fabrcoreapi/agent`)

Create agents, ensure blueprint agents, send messages, check health, and hard-evict agent instances. This is the primary API for programmatic agent interaction.

#### POST `/agent/create` — Create/configure agents (batch)

Creates one or more agents for a principal through that principal's `PrincipalGrain`, so successful agents are added to the principal's tracked-agent list. If the agent already exists it is reconfigured.

| Parameter | Source | Type | Required | Description |
|-----------|--------|------|----------|-------------|
| `x-user-handle` | Header | string | Yes | Principal handle |
| body | Body | `List<AgentConfiguration>` | Yes | Agent configs to create |
| `detailLevel` | Query | `HealthDetailLevel` | No | `Basic` (default), `Detailed`, or `Full` |

**Response** `200 OK`:
```json
{
  "TotalRequested": 2,
  "SuccessCount": 2,
  "FailureCount": 0,
  "Results": [ /* AgentHealthStatus[] */ ]
}
```

#### POST `/agent/blueprint` — Ensure blueprint agents

Applies a canonical `FabrCoreBlueprint` for the principal from `x-user-handle`. The Host runs
registered `IBlueprintExpander` implementations, combines their agent configurations with the
document's `agents`, validates principal scope, and idempotently ensures those agents.

Blueprint processing ignores incoming `ForceReconfigure = true`; use `/agent/create` when an intentional reconfigure is required.

`Name`, `Description`, and `Version` travel with the canonical document. Direct apply does not
persist it; use `/fabrcoreapi/Blueprint` to store a named resource per principal.

| Parameter | Source | Type | Required | Description |
|-----------|--------|------|----------|-------------|
| `x-user-handle` | Header | string | Yes | Target principal whose agents should be ensured |
| body | Body | `FabrCoreBlueprint` | Yes | Canonical blueprint with `agents` and package-owned extension sections |
| `detailLevel` | Query | `HealthDetailLevel` | No | `Basic` (default), `Detailed`, or `Full` |

Bare handles are scoped to `x-user-handle`. Fully-qualified handles are accepted only when their principal prefix matches `x-user-handle`; cross-principal blueprint handles return `400 Bad Request`.

Canonical stored-resource routes:

| Method | Route | Purpose |
|---|---|---|
| `GET` | `/fabrcoreapi/Blueprint` | List the principal's blueprint names |
| `GET` | `/fabrcoreapi/Blueprint/{name}` | Read one canonical blueprint |
| `PUT` | `/fabrcoreapi/Blueprint/{name}` | Save or replace one blueprint |
| `DELETE` | `/fabrcoreapi/Blueprint/{name}` | Delete one blueprint |
| `POST` | `/fabrcoreapi/Blueprint/{name}/apply` | Apply a stored blueprint |

**Request**:
```json
{
  "name": "support-workspace",
  "version": "2026-06-06",
  "agents": [
    {
      "handle": "assistant",
      "agentType": "chat-agent",
      "models": "default",
      "systemPrompt": "You help the user triage support work.",
      "plugins": [ "Tickets" ],
      "args": {
        "Tickets:Queue": "support"
      }
    }
  ]
}
```

**Response** `200 OK`:
```json
{
  "Name": "support-workspace",
  "Version": "2026-06-06",
  "TotalRequested": 1,
  "SuccessCount": 1,
  "FailureCount": 0,
  "Results": [ /* AgentHealthStatus[] */ ]
}
```

#### GET `/agent/health/{handle}` — Get agent health

| Parameter | Source | Type | Required |
|-----------|--------|------|----------|
| `x-user-handle` | Header | string | Yes |
| `handle` | Route | string | Yes |
| `detailLevel` | Query | `HealthDetailLevel` | No |

**Response** `200 OK`: `AgentHealthStatus` (see models below).

#### DELETE `/agent/{handle}` — Evict/delete an agent

Permanently removes an agent instance for the principal handle. This is a hard-delete operation, not a reset: it unregisters timers and reminders, removes stream subscriptions, clears the `AgentGrain` persisted Orleans state, removes management registry and principal tracking entries, and deactivates the grain.

| Parameter | Source | Type | Required |
|-----------|--------|------|----------|
| `x-user-handle` | Header | string | Yes |
| `handle` | Route | string | Yes |

**Response** `200 OK`: `AgentEvictionResult` (see models below).

**Response** `409 Conflict`: agent is actively processing a message. Retry later; v1 does not force-delete active `OnMessage` work.

#### POST `/agent/chat/{handle}` — Send chat message

Simple request/response chat. Blocks until the agent responds.

| Parameter | Source | Type | Required |
|-----------|--------|------|----------|
| `x-user-handle` | Header | string | Yes |
| `handle` | Route | string | Yes |
| body | Body | `string` | Yes |

**Response** `200 OK`: `AgentMessage` — the agent's reply.

#### POST `/agent/event/{handle}` — Send event (fire-and-forget)

| Parameter | Source | Type | Required |
|-----------|--------|------|----------|
| `x-user-handle` | Header | string | Yes |
| `handle` | Route | string | Yes |
| body | Body | `EventMessage` | Yes |

**Response** `202 Accepted`.

---

### File API (`/fabrcoreapi/file`)

Temporary file storage with TTL-based expiration. Agents and plugins use this to exchange files (images, documents, audio) via `AgentMessage.Files` which holds file IDs. A background `FileCleanupService` purges expired files automatically.

#### POST `/file/upload` — Upload a file

| Parameter | Source | Type | Required | Description |
|-----------|--------|------|----------|-------------|
| `file` | Form | `IFormFile` | Yes | The file to upload |
| `ttlSeconds` | Query | int | No | Seconds until expiration (default from `FileStorageSettings.DefaultTtlSeconds`, typically 300) |

**Response** `200 OK`: `string` — the file ID (use this in `AgentMessage.Files`).

#### GET `/file/{fileId}` — Download a file

Returns the file contents with the correct `Content-Type`. Supports HTTP range requests for large files.

**Response** `200 OK`: file stream with content type.

#### GET `/file/{fileId}/info` — Get file metadata

**Response** `200 OK`:
```json
{
  "FileId": "abc123",
  "OriginalFileName": "report.pdf",
  "ExpiresAt": "2026-04-02T12:00:00Z",
  "FileSize": 102400,
  "ContentType": "application/pdf"
}
```

#### DELETE `/file/{fileId}` — Delete a file

Deletes a temporary file before its TTL expires.

**Response** `204 No Content`: file existed and was deleted.

**Response** `404 Not Found`: no file existed for the supplied ID.

---

### Storage API (`/fabrcoreapi/storage`)

Typed principal-handle-scoped entity storage for application data. Values are sent and returned as JSON over HTTP, but consumers use generic .NET values through `FabrCore.Sdk.IFabrCoreHostApiClient` or `IFabrCoreStorageProvider`.

The Host stores each value internally in an envelope:

| Field | Purpose |
|-------|---------|
| `ValueJson` | Serialized value JSON |
| `ValueType` | Metadata containing the original .NET type name |
| `CreatedUtc` | First write time |
| `UpdatedUtc` | Last write time |

Storage uses the configured Orleans grain storage provider named `FabrCoreOrleansConstants.StorageProviderName` (`"fabrcoreStorage"`). With the simple `AddFabrCoreServer` path, `ClusteringMode: Localhost` uses Orleans memory grain storage, so typed storage entities and grain state are lost when the process exits. Use `SqlServer` (FabrCore.Host package), `AzureStorage` (FabrCore.Host.AzureStorage package), or custom Orleans storage for restart-safe persistence.

Addressing:
- `x-user-handle` is the principal handle partition and ACL boundary.
- `container` is the logical bucket, mapped to the Orleans state name.
- `entityKey` is the key within the `principalHandle/container` partition. The route is a catch-all, so slash-delimited keys are allowed.

#### GET `/storage/{container}/{entityKey}` — Read an entity

| Parameter | Source | Type | Required |
|-----------|--------|------|----------|
| `x-user-handle` | Header | string | Yes |
| `container` | Route | string | Yes |
| `entityKey` | Route | string | Yes |

**Response** `200 OK`: the stored JSON value.

**Response** `404 Not Found`: no value exists.

#### PUT `/storage/{container}/{entityKey}` — Create or replace an entity

| Parameter | Source | Type | Required |
|-----------|--------|------|----------|
| `x-user-handle` | Header | string | Yes |
| `container` | Route | string | Yes |
| `entityKey` | Route | string | Yes |
| body | Body | JSON value | Yes |

**Response** `204 No Content`.

If a PUT returns a non-success status, SDK callers receive an `HttpRequestException` whose message includes the status code, reason phrase, and response body. Log the exception message when diagnosing `400 Bad Request`; validation details are expected to be in the response body.

#### DELETE `/storage/{container}/{entityKey}` — Delete an entity

| Parameter | Source | Type | Required |
|-----------|--------|------|----------|
| `x-user-handle` | Header | string | Yes |
| `container` | Route | string | Yes |
| `entityKey` | Route | string | Yes |

**Response** `204 No Content`: a value existed and was deleted.

**Response** `404 Not Found`: no value existed.

Pitfalls:
- This is CRUD-only in v1: no list/query API, no partial updates, and no ETags.
- Upserts are last-writer-wins.
- `ValueType` is informational; reads deserialize into the caller-requested type.
- Do not resolve Orleans `IGrainStorage` directly from application code. Use the FabrCore SDK or Host services so Orleans does not leak into clients.
- Host-internal `IFabrCoreStorageProvider` calls are principal-handle-free and use the system partition. For principal-scoped data, go through the principal-handle-scoped API/client or a Host service that explicitly supplies the principal handle.

### Harness Skill Administration (`/fabrcoreapi/admin/v1/principals/{principalId}/skills`)

FabrCoreAdmin-protected endpoints list, inspect, publish, and delete immutable principal-scoped harness skills. PUT streams one ZIP; the archive is validation transport only and is never retained through the File API. Normalized manifests and textual resources use typed Storage container `fabrcore.harness-skills` with no TTL. Catalog mutations are serialized by a principal-keyed Orleans grain on `fabrcoreStorage`.

Typed methods are `ListHarnessSkillsAsync`, `GetHarnessSkillAsync`, `PublishHarnessSkillAsync`, and `DeleteHarnessSkillAsync`. See **fabrcore-harness → references/skills.md** for routes, package rules, limits, exact-version assignment, and runtime caching.

An agent published over A2A advertises the harness skills it loads on its agent card, resolved against the catalog of the principal it runs as — see **fabrcore-a2a**. Publish to that principal (`a2a` by default), not to the one you administer from.

---

### Discovery API (`/fabrcoreapi/discovery`)

Introspect available agent types, plugins, and tools selected by `RegistryAssemblies` (or legacy process-wide discovery when it is null). Returns full registry metadata including capabilities, notes, and method descriptions.

Discovery is type-level, not instance-level. Evicting an agent removes that created agent from diagnostics/principal tracking, but it does not remove the agent class/alias from `/discovery` unless the assembly/type is removed from the host.

#### GET `/discovery` — List all registered types

**Response** `200 OK`:
```json
{
  "agents": [
    {
      "typeName": "MyProject.Agents.JobAgent",
      "aliases": ["job-agent"],
      "description": "Manufacturing job management agent",
      "capabilities": "Manages manufacturing jobs — lookup, status tracking, priority changes.",
      "notes": [
        "Requires a job number in context before most tools will work.",
        "Do not use for quoting — use the quotes-agent instead."
      ],
      "methods": []
    }
  ],
  "plugins": [
    {
      "typeName": "MyProject.Plugins.WeatherPlugin",
      "aliases": ["weather"],
      "description": "Real-time weather data plugin",
      "capabilities": "Current conditions, forecasts, and severe weather alerts.",
      "notes": ["Requires weather:ApiKey in Args."],
      "methods": [
        { "name": "GetCurrentWeather", "description": "Get current weather conditions for a location" },
        { "name": "GetForecast", "description": "Get a 5-day weather forecast for a location" }
      ]
    }
  ],
  "tools": [
    {
      "typeName": "MyProject.Tools.UtilityTools.FormatJson",
      "aliases": ["format-json"],
      "description": "Format a JSON string with proper indentation",
      "capabilities": "JSON pretty-printing with standard indentation.",
      "notes": [],
      "methods": [
        { "name": "FormatJson", "description": "Format a JSON string with proper indentation" }
      ]
    }
  ]
}
```

Each entry contains:
- `typeName` — Full .NET type name (or `Type.Method` for standalone tools)
- `aliases` — Alias strings used in `AgentConfiguration` (`AgentType`, `Plugins`, `Tools`)
- `description` — From `[Description]` attribute on the class (agents/plugins) or method (tools); null if not set
- `capabilities` — From `[FabrCoreCapabilities]` attribute (null if not set)
- `notes` — From `[FabrCoreNote]` attributes (empty array if none)
- `methods` — Tool method names and `[Description]` text (plugins list all tool methods; standalone tools list the single method)

**Collision detection:** If two different types share the same alias, the response includes a `collisions` array (omitted when empty):
```json
{
  "collisions": [
    {
      "alias": "my-agent",
      "category": "agent",
      "types": ["ProjectA.Agents.MyAgent", "ProjectB.Agents.MyAgent"]
    }
  ]
}
```

Each collision lists the alias, the category (`agent`, `plugin`, or `tool`), and all competing type names. The last type scanned wins the alias. Collisions are also logged as warnings at startup.

---

### Embeddings API (`/fabrcoreapi/embeddings`)

Generate vector embeddings for text using the configured embedding model.

#### POST `/embeddings` — Single text embedding

**Request**:
```json
{ "Text": "The quick brown fox" }
```

**Response** `200 OK`:
```json
{ "Vector": [0.012, -0.034, ...], "Dimensions": 1536 }
```

#### POST `/embeddings/batch` — Batch embeddings (max 2048 items)

**Request**:
```json
{
  "Items": [
    { "Id": "doc-1", "Text": "First document" },
    { "Id": "doc-2", "Text": "Second document" }
  ]
}
```

**Response** `200 OK`:
```json
{
  "Results": [
    { "Id": "doc-1", "Vector": [...], "Dimensions": 1536 },
    { "Id": "doc-2", "Vector": [...], "Dimensions": 1536 }
  ]
}
```

---

### ChatCompletion API (`/fabrcoreapi/ChatCompletion`)

Send a chat completion request to the configured LLM. Uses `IFabrCoreChatClientService` to resolve the model by name from `fabrcore.json`. Designed for single-turn completions (no streaming, no tool calling).

#### POST `/ChatCompletion` — Chat completion

**Request**:
```json
{
  "Messages": [
    { "Role": "user", "Content": "Extract entities from this text..." }
  ],
  "Options": {
    "Model": "gpt-4o-mini",
    "MaxOutputTokens": 2048,
    "Temperature": 0.2
  }
}
```

`Options` is optional. All fields inside `Options` are optional. Supported options: `Model` (default: `"default"`), `MaxOutputTokens`, `Temperature`, `TopP`, `TopK`, `StopSequences`, `FrequencyPenalty`, `PresencePenalty`.

**Response** `200 OK`:
```json
{
  "Text": "The extracted response text...",
  "Model": "gpt-4o-mini",
  "Usage": { "InputTokens": 150, "OutputTokens": 80 }
}
```

**HTTP fallback pattern** — external applications can use `IFabrCoreHostApiClient.GetChatCompletionAsync()` which POSTs to this endpoint on the server host. On a server host (`AddFabrCoreServer`), resolve `IFabrCoreChatClientService` directly from DI.

---

### Model Config API (`/fabrcoreapi/modelconfig`)

Read model configuration and API keys from the Host's active configuration store. Both endpoints
require the `FabrCoreAdmin` Bearer policy because the API-key response contains secret material.
Set `FabrCore:AdminAuthentication:ApiKey` to the same value in the Host and any separate SDK
process that uses these routes.

Agents running in the Host process do not use these HTTP routes: `AddFabrCoreServices` registers
an `IFabrCoreModelConfigurationResolver` backed directly by the active local-file, Cloud Server,
or custom `IFabrCoreConfigurationStore` implementation. The HTTP path is only the remote fallback.

#### GET `/modelconfig/model/{name}` — Get model configuration

**Response** `200 OK`:
```json
{
  "Name": "default",
  "Provider": "OpenAI",
  "Uri": null,
  "Model": "gpt-4o",
  "ApiKeyAlias": "openai-key",
  "Authentication": "ApiKey",
  "ManagedIdentityClientId": null,
  "TimeoutSeconds": 120,
  "MaxOutputTokens": 16384,
  "ReasoningEffort": "none",
  "ContextWindowTokens": 128000
}
```

`ApiKeyAlias` is null when `Authentication` is `ManagedIdentity`. A separate SDK process that resolves such a model
through this route signs in with its own identity, not the Host's.

#### GET `/modelconfig/apikey/{alias}` — Get API key value

**Response** `200 OK`: `{ "Value": "sk-..." }`

---

### Diagnostics API (`/fabrcoreapi/diagnostics`)

Monitor and manage agent/principal lifecycle across the cluster. The `users` route name is a compatibility name; it returns principal entries from the management registry.

#### GET `/diagnostics/agents` — List all agents

| Parameter | Source | Type | Required | Description |
|-----------|--------|------|----------|-------------|
| `status` | Query | string | No | Filter by status (e.g., `"Active"`, `"Deactivated"`) |

**Response** `200 OK`:
```json
{
  "Count": 5,
  "Agents": [ /* AgentInfo[] */ ]
}
```

#### GET `/diagnostics/agents/{key}` — Get specific agent info

**Response** `200 OK`: `AgentInfo` or `404` if not found.

#### GET `/diagnostics/users` — List all principals

Compatibility route name: these are principals, not a separate user profile model. The optional `status` query filters by registry status.

| Parameter | Source | Type | Required | Description |
|-----------|--------|------|----------|-------------|
| `status` | Query | string | No | Filter by status (e.g., `"Active"`, `"Deactivated"`) |

**Response** `200 OK`:
```json
{
  "Count": 3,
  "Users": [ /* AgentInfo[] with EntityType = Principal */ ]
}
```

#### GET `/diagnostics/agents/statistics` — Cluster statistics

**Response** `200 OK`: `{ "Total": 10, "Active": 8, "Deactivated": 2 }` plus implementation-specific agent/principal breakdown keys when available.

#### POST `/diagnostics/agents/purge` — Purge old deactivated agents

Removes old deactivated agent entries from the diagnostics/management registry only. It does not purge principal entries, and it does not clear `AgentGrain` persisted state, timers, reminders, or stream subscriptions. Use `DELETE /agent/{handle}` for hard eviction.

| Parameter | Source | Type | Required | Description |
|-----------|--------|------|----------|-------------|
| `olderThanHours` | Query | int | No | Hours threshold (default 24) |

**Response** `200 OK`: `{ "PurgedCount": 3, "Message": "Purged 3 agents deactivated more than 24 hours ago" }`

---

### Verifiable Execution API (`/fabrcoreapi/monitor/verifiable-execution`)

Export and verify signed execution evidence when verifiable execution is enabled.

| Method | Route | Purpose |
|--------|-------|---------|
| `GET` | `/monitor/verifiable-execution/operations/{traceId}` | Return the evidence bundle for an operation |
| `GET` | `/monitor/verifiable-execution/operations/{traceId}/bundle` | Alias for bundle export |
| `GET` | `/monitor/verifiable-execution/operations/{traceId}/verify` | Verify the stored bundle server-side |
| `POST` | `/monitor/verifiable-execution/operations/{traceId}/verify` | Verify the stored bundle server-side |

External systems should prefer bundle export plus local verification against their own trust roots. Use `fabrcore-spiffe` for signer/store/trust-bundle details.

---

### Response Models

**`FabrCoreBlueprint`** — posted to `/agent/blueprint` or stored through
`/fabrcoreapi/Blueprint/{name}`:

| Field | Type | Description |
|-------|------|-------------|
| `Name` | string? | Optional blueprint name for caller traceability |
| `Description` | string? | Optional human-readable purpose |
| `Version` | string? | Optional blueprint version |
| `Agents` | List\<AgentConfiguration\> | Agent configurations to ensure for the principal named by `x-user-handle` |
| `Extensions` | Dictionary\<string, JsonElement\> | Top-level package-owned extension data; serialized with `JsonExtensionData` |

`AgentBlueprintRequest` and SDK `EnsureBlueprintAgentsAsync` are agents-only compatibility
surfaces. Prefer `FabrCoreBlueprint` for new code, especially squad or cloud fleet delivery.

**`AgentBlueprintResponse`** — returned by `/agent/blueprint`:

| Field | Type | Description |
|-------|------|-------------|
| `Name` | string? | Echoed blueprint name |
| `Version` | string? | Echoed blueprint version |
| `TotalRequested` | int | Number of blueprint agents requested |
| `SuccessCount` | int | Number of healthy results |
| `FailureCount` | int | Number of non-healthy results |
| `Results` | List\<AgentHealthStatus\> | Health result for each requested agent |

**`AgentHealthStatus`** — returned by create and health endpoints:

| Field | Type | Level | Description |
|-------|------|-------|-------------|
| `Handle` | string | Basic | Agent handle |
| `State` | `HealthState` | Basic | `Healthy`, `Degraded`, `Unhealthy`, `NotConfigured` |
| `Timestamp` | DateTime | Basic | When health was collected (UTC) |
| `IsConfigured` | bool | Basic | Whether agent has been configured |
| `Message` | string? | Basic | Human-readable status message |
| `AgentType` | string? | Detailed | Agent type alias |
| `Uptime` | TimeSpan? | Detailed | Time since activation |
| `MessagesProcessed` | long? | Detailed | Total messages handled |
| `ActiveTimerCount` | int? | Detailed | Active timer count |
| `ActiveReminderCount` | int? | Detailed | Active reminder count |
| `StreamCount` | int? | Detailed | Stream subscription count |
| `Configuration` | AgentConfiguration? | Detailed | Full agent config |
| `ProxyHealth` | ProxyHealthStatus? | Full | Proxy-level health |
| `ActiveStreams` | List\<string\>? | Full | Stream names |
| `Diagnostics` | Dictionary\<string,string\>? | Full | Diagnostic key-value pairs |

**`AgentEvictionResult`** — returned by agent eviction:

| Field | Type | Description |
|-------|------|-------------|
| `Handle` | string | Full agent grain key (`principalHandle:agentHandle`) |
| `Success` | bool | Whether eviction completed |
| `Existed` | bool | Whether any agent state/registry/tracking evidence existed |
| `Message` | string? | Human-readable result |
| `TimersDisposed` | int | Active Orleans timers disposed |
| `RemindersUnregistered` | int | Persistent Orleans reminders unregistered |
| `StreamSubscriptionsRemoved` | int | Stream subscription handles unsubscribed |
| `StateCleared` | bool | Whether `AgentGrain` persisted state was cleared |
| `RegistryRemoved` | bool | Whether diagnostics/management registry entry was removed |
| `PrincipalTrackingRemoved` | bool | Whether owning principal tracked-agent entry was removed |
| `Timestamp` | DateTime | When eviction completed (UTC) |

**`AgentInfo`** — returned by diagnostics endpoints:

| Field | Type | Description |
|-------|------|-------------|
| `Key` | string | Grain key |
| `AgentType` | string | Agent type alias |
| `Handle` | string | Full handle |
| `Status` | `AgentStatus` | `Active` or `Deactivated` |
| `ActivatedAt` | DateTime | When activated |
| `DeactivatedAt` | DateTime? | When deactivated (if applicable) |
| `DeactivationReason` | string? | Reason for deactivation |
| `EntityType` | `EntityType` | `Agent` or `Principal` |

**`FileMetadata`** — returned by file info endpoint:

| Field | Type | Description |
|-------|------|-------------|
| `FileId` | string | Unique file ID |
| `OriginalFileName` | string | Original upload filename |
| `ExpiresAt` | DateTime | When the file will be cleaned up |
| `FileSize` | long | File size in bytes |
| `ContentType` | string | MIME content type |

---

## WebSocket v2

`/ws` is the authenticated live-principal transport. Obtain a 30-second, single-use ticket from authenticated `POST /fabrcoreapi/ws/ticket`, then offer `fabrcore.v2` and `fabrcore.ticket.<token>` as subprotocols. The first frame must be `hello` with a stable `clientId` and optional checkpoint. Production browser origins require a non-empty `AllowedWebSocketOrigins`; headless clients may omit Origin.

The camel-case envelope supports `message.send`, `event.send`, `agent.reset`, `agent.health.get`, `agents.tracked.list`, `agent.tracked.check`, and `agents.shared.list`. `message.send` uses explicit `async` or `requestResponse` delivery mode independent of `AgentMessage.Kind`. Sender/source fields are replaced with the authenticated principal.

Agent creation, reconfiguration, Blueprint application, and arbitrary provisioning are intentionally not WebSocket capabilities. Use the HTTP/Blueprint APIs before connecting. The legacy raw-`AgentMessage`, `command/createagent`, header, and query contracts are removed.

Server-to-client `delivery` frames are durable, ordered, and at-least-once per stable client id. Clients explicitly ACK sequence numbers; reconnect may replay duplicates. A `gap` requires HTTP resynchronization. `FabrCore.Client.WebSocket` supplies typed methods, checkpoints, ACKs, fresh-ticket reconnect, and `ResyncRequired` notification.

## OpenTelemetry exporter setup

FabrCore depends only on **`OpenTelemetry.Api` v1.18.0** — no exporter is bundled. `UseFabrCoreServer` registers a process-wide `ActivityListener` for every `FabrCore.*` `ActivitySource` (see `src/FabrCore.Host/FabrCoreHostExtensions.cs:123-132`), so `Activity` instances materialize even without a full TracerProvider. To actually **see** spans, register your own exporter:

```csharp
// In your Program.cs, after AddFabrCoreServer:
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddSource("FabrCore.*")              // pick up every FabrCore ActivitySource
        .AddHttpClientInstrumentation()       // optional but recommended
        .AddAspNetCoreInstrumentation()       // optional for server
        .AddOtlpExporter(o =>                 // OR .AddJaegerExporter() / .AddConsoleExporter()
        {
            o.Endpoint = new Uri("http://localhost:4317");
        }))
    .WithMetrics(metrics => metrics
        .AddMeter("FabrCore.*")               // FabrCore meters (Host.Extensions, Host grains, SDK, ...)
        .AddOtlpExporter());
```

NuGet packages to add to your host project: `OpenTelemetry.Extensions.Hosting`, `OpenTelemetry.Exporter.OpenTelemetryProtocol` (or the console/jaeger exporter of your choice).

### ActivitySource names emitted by FabrCore

| Source | Emitted by | When |
|---|---|---|
| `FabrCore.Host.AgentGrain` | `AgentGrain.ReceivedChatMessage` / `OnMessage` / `OnMessageBusy` | Inbound agent stream messages, including underscore-prefixed system messages that are recorded then ignored before `OnMessage`; ingress spans are parented on the message's `TraceId`/`SpanId` when present |
| `FabrCore.Host.Extensions` | `FabrCoreHostExtensions` | Server configuration / startup |
| `FabrCore.Host.WebSocketSession` | `WebSocketSession` | Every WebSocket frame ingress; honors `traceparent` |
| `FabrCore.Host.WebSocketMiddleware` | WebSocket middleware | Connection accept/reject |
| `FabrCore.Sdk.AgentProxy` | `FabrCoreAgentProxy.InternalOnMessage` | Inside every agent's lifecycle method |

Filter by prefix (`AddSource("FabrCore.*")`) to pick all of them up in one line.

### Meters emitted by FabrCore

- `FabrCore.Host.Extensions` — `fabrcore.host.server.configured`, `fabrcore.host.errors`
- `FabrCore.Host.PrincipalGrain` — principal-scoped message, stream, observer, tracked-agent, and error counters

### Correlating with the in-process monitor

`MonitoredMessage.TraceId` and `MonitoredLlmCall.TraceId` are the same W3C 32-char hex values stamped by `StartIngressActivity` and visible in your exporter. Join on `TraceId` to pivot between in-process monitor queries (agent/tool/LLM provenance) and external span timing views. See **fabrcore-agentmonitor → Correlating with OpenTelemetry traces** and **fabrcore-messaging → Correlation and Tracing**.

## IAgentManagementProvider

Pluggable provider for agent/principal registration and lifecycle tracking:

```csharp
public interface IAgentManagementProvider
{
    Task RegisterAgentAsync(string key, string agentType, string handle);
    Task DeactivateAgentAsync(string key, string reason);
    Task RegisterPrincipalAsync(string principalHandle);
    Task DeactivatePrincipalAsync(string principalHandle, string reason);
    Task<List<AgentInfo>> GetAllAsync();
    Task<List<AgentInfo>> GetByStatusAsync(AgentStatus status);
    Task<AgentInfo?> GetByKeyAsync(string key);
    Task<List<AgentInfo>> GetByEntityTypeAsync(EntityType entityType, AgentStatus? status = null);
    Task<int> PurgeDeactivatedAsync(TimeSpan olderThan);
    Task<Dictionary<string, int>> GetStatisticsAsync();
}
```

Default: `OrleansAgentManagementProvider`. Override with `UseAgentManagementProvider<T>()`.

## Extension Methods

```csharp
// Server setup
public static WebApplicationBuilder AddFabrCoreServer(
    this WebApplicationBuilder builder, FabrCoreServerOptions? options = null)

// Server middleware
public static WebApplication UseFabrCoreServer(
    this WebApplication app, FabrCoreServerOptions? options = null)

// Server options
public FabrCoreServerOptions UseTimeProvider(TimeProvider provider)
public FabrCoreServerOptions UseTimeProvider<TTimeProvider>()
    where TTimeProvider : TimeProvider
```

## Deployment Considerations

1. **Single Server (Dev)** — Use `Localhost` clustering for throwaway state, runs on any machine
2. **Single Server (Prod)** — Use `SqlServer` clustering for persistent state
3. **Multi-Server** — Use `SqlServer` or `AzureStorage` clustering
4. **Azure** — Use `AzureStorage` clustering, deploy as App Service or Container App
5. **Docker** — Standard ASP.NET Core containerization applies

## Troubleshooting

**Agent not responding:**
1. Check `fabrcore.json` — ensure model name and API key are correct
2. Verify agent type matches `[AgentAlias]` value
3. Check server logs for Orleans activation errors

**Plugin tools not appearing:**
1. Verify `[PluginAlias]` matches the name in `AgentConfiguration.Plugins`
2. Ensure the plugin assembly is referenced and loaded; use `AdditionalAssemblies` only for a dynamically selected or otherwise unloaded package
3. Check that tool methods have `[Description]` attributes
