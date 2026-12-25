---
name: fabrcore
description: "FabrCore 2.0 overview, architecture, runtime modes, packages and project templates for distributed .NET AI agents. Use for getting started and choosing a specialized skill; use fabrcore-releases for upgrades from 1.6, 1.7 or 1.8."
allowed-tools: "Bash(dotnet:*) Bash(mkdir:*) Bash(ls:*) Bash(pwsh:*) Bash(powershell:*) Bash(git:*) Bash(dir:*)"
metadata:
  author: FabrCore
  version: 2.0.0
  documentation: https://fabrcore.ai/docs
---

# FabrCore Development Skill

## Cloud management included in 2.0.0

For remote cluster management use
[fabrcore-cloud-administration](../fabrcore-cloud-administration/SKILL.md): vendor-neutral
HTTP administration, complete principal/ACL management, blueprint preview/deployment,
agent configuration/lifecycle, read-only diagnostic conversations, paged monitoring
and execution evidence exports. Insights is Vulcan365's implementation, not a required
dependency. Cloud long polling is separate from the existing agent WebSocket transport.
All of these features belong to the 2.0 release; do not describe them as a later update.


## FabrCore 2.0 baseline

FabrCore 2.0 GA targets .NET 10. Host includes SQL Server, Memory and GraphRAG; shared service contracts live in Core and remote Memory clients/harness integration in SDK. Use fabrcore-releases for migrations from 1.6, 1.7 or 1.8. Standalone defaults to in-memory runtime state and trusted cross-principal messaging; ConnectionStrings:FabrCore enables SQL features and enforced ACL.

Build distributed AI agent systems with FabrCore — an open-source .NET 10 framework for creating, hosting, and orchestrating AI agents on Microsoft Orleans.

For release upgrades, use [fabrcore-releases](../fabrcore-releases/SKILL.md).

Credential protection is automatic in FabrCore Host: in-memory Localhost uses
ephemeral keys; SQL persistence uses an encrypted shared database key ring. SQL
credential consumers require a deployment certificate, while registration and
repository selection are handled by FabrCore. See
[automatic credential protection](../fabrcore-server/SKILL.md#automatic-credential-protection)
before adding application-level Data Protection setup.

## Quick Reference

| Concept | Type | Key Class/Interface | Skill |
|---------|------|-------------------|-------|
| Agent | Business logic actor | `FabrCoreAgentProxy`, `TryGetStateAsync` | fabrcore-agent |
| Cloud administration | Vendor-neutral cluster management | `FabrCoreAdministrationClient` | fabrcore-cloud-administration |
| Authenticated connections | Optional user/app credentials, Agent ID, client consent | `IAgentConnections`, `FabrCoreConnectionsClient` | [fabrcore-connections](../fabrcore-connections/SKILL.md) |
| Outbound Copilot / Work IQ | Remote agents behind FabrCore handles | `RemoteAgent`, `AddFabrCoreRemoteAgents()` | [fabrcore-connections](../fabrcore-connections/SKILL.md) |
| Agent Blueprint | Canonical stored/apply manifest | `FabrCoreBlueprint`, `IBlueprintExpander`, `/fabrcoreapi/Blueprint` | fabrcore-server |
| Agent Eviction | Hard-delete an agent instance | `AgentEvictionResult`, `DELETE /fabrcoreapi/Agent/{handle}` | fabrcore-server, fabrcore-orleans |
| Agent Framework | LLM agent runtime | `AIAgent`, `AgentSession` | fabrcore-agentframework |
| Agent Harness | Todos, plan/execute modes, iteration loop, background delegation | `CreateFabrCoreHarnessAgent()`, `FabrCoreHarnessResult`, `HarnessLoopMode` | fabrcore-harness |
| Harness Skills | Principal-scoped, exact-version managed Agent Skills | `_HarnessSkills`, `FabrCoreStoredAgentSkillsSource`, `AgentSkillsProvider` | fabrcore-harness, fabrcore-server |
| Background Delegation | Model-driven fan-out to other agents | `FabrCoreBackgroundAgent`, `AgentRosterBuilder` | fabrcore-harness |
| Plugin | Stateful tool collection | `FabrCorePlugin` (updated SDK) or `IFabrCorePlugin` | [fabrcore-plugins-tools](../fabrcore-plugins-tools/SKILL.md) |
| C# scripting | Per-plugin NuGet environments and fresh worker processes | `CSharpScriptingPluginBase`, `AddFabrCoreScripting()` | [fabrcore-scripting](../fabrcore-scripting/SKILL.md) |
| Standalone Tool | Single static method | `[ToolAlias]` attribute | fabrcore-plugins-tools |
| Registry Metadata | Capabilities & notes | `[FabrCoreCapabilities]`, `[FabrCoreNote]` | fabrcore-agent, fabrcore-plugins-tools |
| Server/Host | Orleans silo + REST API | `AddFabrCoreServer()`, `UseTimeProvider(...)` | fabrcore-server (includes full REST API docs with I/O models) |
| Orleans | Distributed runtime | Clustering, Persistence, `TimeProvider` | fabrcore-orleans |
| API Client | HTTP client access | `FabrCore.Sdk.IFabrCoreHostApiClient` | fabrcore-server |
| Entity Storage | Typed key/value app data | `IFabrCoreStorageProvider`, `FabrCore.Sdk.IFabrCoreHostApiClient` | fabrcore-server, fabrcore-orleans |
| Handle Access | Principal handle/agent handle parsing | `IFabrCoreAgentHost.GetUserHandle()` (legacy name), `GetAgentHandle()` | fabrcore-agent |
| Messaging | Agent communication | `AgentMessage`, `AgentMessage.IsSystemMessage`, `HandleUtilities` | fabrcore-messaging |
| Principal Delivery | Durable proactive/out-of-turn delivery | `SendToUserAsync`, `IPrincipalMessageRelay`, `PrincipalDeliveryTarget` | fabrcore-principal-delivery |
| ACL | Principals, roles, groups, permission grants | `IAclEvaluator`, `PermissionGrant`, `AclController` | fabrcore-acl |
| Security Audit | ACL decisions, boundary crossings | `IAuditProvider`, `AuditEvent` | fabrcore-acl |
| MCP | External tool protocol | `McpServerConfig` | fabrcore-mcp |
| Microsoft 365 Copilot | Copilot/Teams channel addon | `AddMicrosoft365Copilot()`, `Microsoft365CopilotOptions` | fabrcore-microsoft365copilot |
| A2A | Agent2Agent protocol endpoints (in `FabrCore.Host`) | `A2A:Enabled`, `A2AOptions`, agent cards | fabrcore-a2a |
| Memory | Durable scoped agent memory | `AddFabrCoreServer()` in SQL mode, `IAgentMemoryService` | fabrcore-services-memory |
| GraphRAG | Scoped knowledge ingestion/search | `AddFabrCoreServer()` in SQL mode, `IKnowledgeSearchService` | fabrcore-graphrag |
| Surface | OSS command-center UI | `AddFabrCoreSurface()`, `SurfaceChatLink` | fabrcore-surface |
| Squads | Blueprint-defined agent squads | `SurfaceSquadType`, `squads` extension | fabrcore-surface |
| Configuration | Agent definition | `AgentConfiguration` | fabrcore-server |
| Telemetry | W3C TraceContext on every message | `AgentMessageTelemetry`, `StampFromActivity`, `StartIngressActivity` | fabrcore-messaging (surface), fabrcore-server (exporter setup) |
| Verifiable Execution | Signed/tamper-evident agent/event evidence | `IVerifiableExecutionStore`, `IVerifiableExecutionSigner`, `VerifiableExecutionEnvelope` | fabrcore-spiffe |

## Blueprints

A Blueprint is a canonical `FabrCoreBlueprint` manifest containing agent configurations and
package-owned top-level extensions. Blueprints can be applied directly through
`POST /fabrcoreapi/Agent/blueprint` or stored per principal through
`/fabrcoreapi/Blueprint` CRUD and `/{name}/apply`. Registered `IBlueprintExpander`
implementations expand extensions server-side; Surface owns the top-level `squads` extension.

`AgentBlueprintRequest` and `EnsureBlueprintAgentsAsync` remain agents-only SDK compatibility
surfaces; do not use them for new extension-aware workflows. Use **fabrcore-server** for the
canonical resource API and **fabrcore-surface** for squad definitions.

## Architecture Overview

## Principal vs User Naming

FabrCore's authorization, routing, storage partitioning, and ACL model use **principals**. Some public compatibility names still say `user` or `users`, including `x-user-handle`, `x-fabrcore-userhandle`, `GetUserHandle()`, `HasUserHandle()`, `UserHandle` DTO fields, and `/fabrcoreapi/Diagnostics/users`. Treat those names as legacy wire/API names: the value is a **principal handle**, not a separate end-user profile.

FabrCore layers on top of Orleans (distributed actor model) and Microsoft.Extensions.AI:

```
┌─────────────────────────────────────────────┐
│  Host Layer (Orleans Silo + ASP.NET Core)   │
│  AgentGrain, PrincipalGrain, REST API       │
│  WebSocket, Streams                         │
├─────────────────────────────────────────────┤
│  SDK Layer                                  │
│  FabrCoreAgentProxy, Plugins, Tools, MCP    │
├─────────────────────────────────────────────┤
│  Core Layer (Shared Contracts)              │
│  Interfaces, Models, Configuration          │
└─────────────────────────────────────────────┘
```

- **FabrCore.Core** — Interfaces (`IAgentGrain`, `IPrincipalGrain`), models (`AgentConfiguration`, `AgentMessage`, `EventMessage`, `AgentHealthStatus`, `AgentEvictionResult`), verifiable execution contracts, Orleans surrogates
- **FabrCore.Sdk** — Agent base class (`FabrCoreAgentProxy`), plugin system, tool registry, chat client factory, MCP integration, the two-layer compaction ladder (`ContextCompaction` + `CompactionService`), state persistence, Host API client, typed entity storage contracts, blueprint ensure client types, LLM evidence integration
- **FabrCore.Host** — Orleans grains (`AgentGrain`, `PrincipalGrain`), REST API controllers, streaming, WebSocket, agent service, verifiable execution recording/signing/verification
- **Core service contracts** — open Memory, GraphRAG, and cluster-capability transport contracts
- **Host Memory** — SQL Server 2025-backed durable agent memory, enabled by the feature database
- **Host GraphRAG** — SQL Server 2025-backed scoped knowledge services, enabled by the feature database
- **FabrCore.Scripting** — optional Roslyn worker execution, developer-defined NuGet environments, JSON tool results and bounded artifacts
- **FabrCore.Surface** — optional OSS Blazor command center, Adaptive Cards, and squads

## Prerequisites

- .NET 10 SDK
- Visual Studio 2022+ (17.x) or VS Code with C# Dev Kit
- An LLM API key (Azure OpenAI, OpenAI, OpenRouter, Grok, or Gemini), or an Azure identity with access to an
  [Azure model without keys](../fabrcore-server/SKILL.md#azure-without-api-keys)

## NuGet Packages

For the server (Orleans silo):
```
dotnet add package FabrCore.Host
```

For agents (class library):
```
dotnet add package FabrCore.Sdk
```

Create `fabrcore.json` in the server project root with your LLM provider configuration.

## Configuration Files

FabrCore uses two separate configuration documents:

- `appsettings.json` contains host, client, Orleans, storage, delivery, ACL, audit, and other
  runtime settings. Host runtime settings belong under `FabrCore`; .NET connection strings remain top-level.
  GraphRAG ingestion tuning currently uses the legacy top-level `GraphRag:Ingestion` section.
- With the standard Host, `fabrcore.json` is consumed only as `ModelConfigurations` and `ApiKeys`
  by the local model configuration store. Do not put host runtime sections such as `Orleans`,
  `FileStorage`, or `Acl` at its root. An addon may explicitly document additional sections and
  add this file to `IConfiguration`; Microsoft 365 Copilot is one such exception.

Minimal server `appsettings.json` shape:

```json
{
  "FabrCore": {
    "HostUrl": "http://localhost:5000",
    "Orleans": {
      "ClusterId": "dev",
      "ServiceId": "fabrcore",
      "ClusteringMode": "Localhost"
    }
  }
}
```

Use `fabrcore-server` for the complete host configuration tree, `fabrcore-orleans` for
provider-specific Orleans settings, and `fabrcore-acl` for ACL seeds and audit policy. Environment
variables use the normal .NET double-underscore form, for example
`FabrCore__Orleans__ClusteringMode`.

## Required Using Directives

```csharp
using FabrCore.Core;          // AgentMessage, AgentConfiguration, MessageKind
using FabrCore.Core.Acl;      // IAclEvaluator, PermissionGrant, AclPrincipal, FabrPermissions
using FabrCore.Sdk;           // FabrCoreAgentProxy, FabrCorePlugin, IFabrCoreAgentHost, IFabrCorePlugin, IFabrCoreStorageProvider, IFabrCoreHostApiClient
using FabrCore.Host;          // AddFabrCoreServer, UseFabrCoreServer, FabrCoreServerOptions
using Microsoft.Agents.AI;    // AIAgent, AgentSession, ChatClientAgent
using Microsoft.Extensions.AI; // ChatMessage, ChatRole, IChatClient, AITool
```

## Typed Entity Storage

FabrCore exposes a typed entity key/value store through `FabrCore.Sdk` without exposing Orleans storage types to consumers.

```csharp
public interface IFabrCoreStorageProvider
{
    Task<T?> GetAsync<T>(string container, string entityKey, CancellationToken cancellationToken = default);
    Task UpsertAsync<T>(string container, string entityKey, T value, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(string container, string entityKey, CancellationToken cancellationToken = default);
}
```

Use it for application-level typed data such as preferences, cached lookup results, workflow checkpoints, or small JSON-serializable records. Values are stored internally as JSON inside a FabrCore envelope with value type and timestamps; callers read and write normal .NET types.

Storage is backed by the configured Orleans provider named `FabrCoreOrleansConstants.StorageProviderName` (`"fabrcoreStorage"`). Localhost uses whatever storage Orleans was configured with for localhost, and SQL/Azure/custom modes persist according to their provider.

Principal handle partitioning is part of the Host API: `x-user-handle` is the principal handle partition, `container` is the logical bucket, and `entityKey` is the key inside that `principalHandle/container`. The same `container/entityKey` can exist independently for different principal handles.

Prefer agent custom state (`GetStateAsync`, `TryGetStateAsync`, `SetState`, `FlushStateAsync`) for state private to a single agent. `GetStateAsync<T>` returns `default` for missing, null, or undefined values; use `TryGetStateAsync<T>` when unreadable persisted JSON should be migrated, reset, or ignored instead of failing initialization. Prefer typed entity storage when API clients, host services, plugins, or multiple agents need to share app data by `principalHandle/container/entityKey`.

## Project Templates

Use the asset templates in `assets/` to quickly scaffold new components:
- `assets/agent-template.cs` — Agent class template
- [Plugin class template](assets/plugin-template.cs) uses `FabrCorePlugin`. For SDK v2.2.4 keep `IFabrCorePlugin` and see [plugin compatibility](../fabrcore-plugins-tools/SKILL.md#existing-ifabrcoreplugin-implementations).
- `assets/tool-template.cs` — Standalone tool template
- `assets/server-program.cs` — Server Program.cs
- `assets/fabrcore-json-openai.json` — OpenAI provider config
- `assets/fabrcore-json-azure.json` — Azure OpenAI provider config
- `assets/fabrcore-json-azure-managed-identity.json` — Azure models without API keys
- `assets/appsettings-server.json` — Server appsettings
- `assets/server-csproj.xml` — Server .csproj
- `assets/agents-csproj.xml` — Agents library .csproj

## Scaffolding a Complete System

To scaffold a full FabrCore solution (server + agents):

1. Create solution and projects:
```powershell
dotnet new sln -n MySystem
dotnet new web -n MySystem.Server -o src/MySystem.Server
dotnet new classlib -n MySystem.Agents -o src/MySystem.Agents
dotnet sln add src/MySystem.Server src/MySystem.Agents
```

2. Add NuGet packages:
```powershell
dotnet add src/MySystem.Server package FabrCore.Host
dotnet add src/MySystem.Agents package FabrCore.Sdk
```

3. Add project references:
```powershell
dotnet add src/MySystem.Server reference src/MySystem.Agents
```

4. Copy and customize the asset templates for each project.

For detailed reference on any topic, use the specialized skills listed in the Quick Reference table above.

## Client and UI templates

Use [Surface integration](../fabrcore-surface/references/integration.md) and its current templates
for Blazor chat. The old FabrCore.Client, AddFabrCoreClient and ChatDock templates are retired.
For protocol clients, use FabrCore.Client.WebSocket 2.0.0 (v2 tickets/hello/ACK/replay); for trusted
backend Orleans access use FabrCore.Client.Orleans 2.0.0 and the Orleans skill.
