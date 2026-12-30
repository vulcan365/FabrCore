# Unreleased

## Deliveries to principals survive a restart

- **Conversation endpoints, the delivery outbox and dead letters are now saved.** Grain storage left them out of its JSON, so a
  restart of the host lost messages that were still waiting, and proactive messages in Teams failed until the person wrote again.
  Records from before load as they are. What an earlier version lost can't be recovered: each person's endpoint is saved again
  with their next message.

## A2A 0.3 for Copilot Studio

- **`ProtocolVersion: "0.3"` on an A2A agent, or in `A2A:Defaults`.** FabrCore 2.0 replaced A2A 0.3 with 1.0, but Copilot Studio
  still refuses cards that offer 1.0. An agent can now be published as 0.3, with the 0.3 card, method names and answers.
  The default stays `1.0`, so nothing changes for existing agents. [Setup](docs/a2a.md#a2a-03-for-copilot-studio)

## Azure models without API keys

- **`Authentication: "ManagedIdentity"`.** Azure and FoundryDecision models can sign in with the host's Azure identity
  instead of a key. `ApiKeyAlias` is now optional, and `ManagedIdentityClientId` picks a user-assigned identity. The host
  refuses to start when such a model is misconfigured or has no identity. Models that use keys need no change.
  [Setup](docs/skills/fabrcore-server/SKILL.md#azure-without-api-keys)
- **Decision retries and usage.** Decision calls are tried up to three times when the service is busy, within the model's
  timeout, and now count toward the agent's token usage and budgets.
- **Prompt logging is off by default.** The Azure chat client no longer writes prompts and replies to the log at Debug level.
  Set `FabrCore:LogModelMessageContent` to `true` to restore it.
- **Source change.** `ModelConfiguration.ApiKeyAlias` and `ModelConfigResponse.ApiKeyAlias` are now nullable, so custom code
  that reads them may get a nullable warning.

## Deny rules between agents of one principal

- **An explicit `agent.message.deny` now counts between two agents of the same principal**, for requests, one-way messages
  and events. Before, the evaluator said "denied" but the message still went through. Without such a rule nothing changes:
  agents of one principal may message each other. Replies, system messages and messages to the principal itself stay exempt.
  **Check broad deny rules before upgrading**, such as `agent.message.deny` on `*:*`: they now apply here too.

## Agent connections in tools

Derive new plugins from `FabrCorePlugin` for `Connections`, `AgentHost`, `Config`,
`Logger`, `Services` and alias-specific settings. Override `OnInitializeAsync()`
only when setup is needed. Existing `IFabrCorePlugin` implementations work unchanged.

Proxy-resolved static tools and plugin methods can declare an `IAgentConnections`
parameter. The SDK supplies the owning agent's facade and hides it from the model.
Plugins can also resolve it in `InitializeAsync`. See the
[Entra Agent ID and Graph examples](docs/connections-and-microsoft-integration.md#connections-in-plugins-and-standalone-tools).

## Hunter reliability

- Durable compaction partitions oversized interactions into bounded reference-text fragments, then validates and commits a combined
  handover atomically. Original history remains intact on failure; tool protocol is never partially replaced.
- Failed, unchanged histories back off for five minutes. New history or compaction settings permit an immediate retry.
- Disposing a harness flushes its history and releases its compaction registration, host tracking and cached harness reference.
  `IFabrCoreAgentHost.UntrackChatHistoryProvider` has a default implementation for existing custom hosts.

# 2.2.3

Agents can resolve a Microsoft Foundry Decision deployment by its FabrCore model alias with `GetDecisionClient("decision")`. Call `DecideAsync` with shared state, named questions, and optional image assets to receive the deployment's answers and token usage. The client supports direct calls and Insights gateway routing. [Agent example](docs/skills/fabrcore-agent/SKILL.md#call-a-foundry-decision-deployment)

# 2.2.2

Hosts can expose durable agent registration IDs and bind a managed connection to selected registrations. The connection broker checks the calling registration before issuing or reusing its Entra Agent ID token. Administrators can renew tokens for one binding independently. Agents that do not use a managed connection keep their existing authentication path.

# 2.2.1

## Surface's chat over the WebSocket

- **`FabrCore.Surface.WebSocket`.** A new package for Blazor Server apps that reach a host over `/ws` rather than an Orleans
  cluster connection. `AddFabrCoreSurfaceWebSocket(options)` registers only what Surface's chat needs and one
  `SurfaceWebSocketPrincipalContext` per principal (sent as `x-user-handle`, with the app's key). It reads and acknowledges
  deliveries across the client's reconnects, creates agents over `POST fabrcoreapi/Agent/create` (and again when a restarted host
  reports one it created as not set up), stops a chat waiting when an agent says nothing for `QuietLimit` by delivering an error
  from it, and sends chat fire-and-forget, since proxies cut off a request that waits for the answer.
- **`SurfaceChat`.** A full-page chat with one agent: a history grouped by sender and day, the agent's progress while it works,
  copy on answers, Adaptive Cards, and a message box where Enter sends and Shift+Enter adds a line. It can create the agent
  (`Agent`), change each message before it goes (`ConfigureMessage`), replace the reset (`NewConversation`), take its own
  `Principal`, word problems its own way (`DescribeProblem`) and show page content after the messages (`AfterMessages`). Theme it
  with the `--surface-chat-*` CSS variables.
- **`SurfaceConnectionException`.** A context says which step failed (`NotConfigured`, `Unreachable`, `Refused`, `AgentMissing`).
- **Workspace.** `SendChatAsync` takes a `configure` callback, `ClearTimeline(handle)` forgets one agent's conversation, and
  `AddFabrCoreSurfaceChat()` registers the chat's services without the command center's.
- **`FabrCore.Client.WebSocket`.** A first connection whose ticket is refused (401 or 403) now fails with a non-retryable
  `FabrCoreWebSocketException` instead of retrying until the caller gives up. Once connected, a refusal is still retried.

# Released by 2.2.0

These were listed as unreleased, but tag `v2.2.0` includes them.

## The host's own database comes first

- **`FabrCore:HostDatabase`.** A host deployed with its database sets one connection,
  `FabrCore__HostDatabase__Default`, for every feature: Orleans membership and state, ACL, Memory, GraphRAG and
  operations. `Membership`, `State`, `Acl`, `Memory`, `GraphRag` and `Operations` move one feature each. These are read before
  anything else. A feature they don't cover still uses `ConnectionStrings:FabrCore`, `FabrCore:Database` and `FabrCore:Orleans`
  as before.
- **A cloud server can't move it.** The section is on the cloud blocklist, and what it settles stays above the cloud and runtime
  rule layers, even when a host adds its own in-memory configuration last. Before this, a source added after the environment
  variables put the cloud layer above it. The runtime report shows the keys it covers with source `host`.

## An application connection for every agent of a type

- **`ConnectionProfile.AllowedAgentTypes`.** An application connection (`ClientCredentials` or `AgentIdApplication`) can allow
  every instance of an agent type, whoever owns it, beside the exact handles in `AllowedAgents`. A delegated connection that lists
  a type is refused when it's saved, and a type is never honoured on one. Use it, for example, to give each agent type its own
  Entra Agent ID identity, so a new instance needs no profile change.
- **The caller's type reaches the connection.** `ConnectionCaller` (principal, handle, agent type) comes from host context, and
  `IConnectionService` has overloads that take it. They have default implementations, so existing implementations still compile
  and simply don't see the type. `Connections` in an agent uses them.
- **`IConnectionBindingResolver`.** A host can choose the connection an agent gets for an alias its `connections` argument
  doesn't bind. Without one, it's still the agent's own principal's connection of that name.
- Templates hash as before, so upgrading doesn't end anyone's sign-in.

# Released by 2.1.4

These were listed as unreleased, but tag `v2.1.4` includes them.

## Connecting an account for agents that work without the person

- **Only your own account.** Finishing an `AuthorizationCode` connection with the `microsoft` provider now checks the account
  that signed in. For a person's principal (`entra-{tid}-{oid}`), it must be that same person, or nothing is connected and the
  call fails with `access-denied`. The connection records the account's object id, as a chat's token already did, rather than
  its pairwise `sub`.
- **The provider offers the right account.** `POST /fabrcoreapi/connections/v1/begin` adds `login_hint` from the caller's
  token (`login_hint`, `preferred_username` or `upn`), for any provider but Google.
- **A lapse is told, once.** When the provider refuses a connection's refresh token (`invalid_grant`, `interaction_required`,
  `consent_required`), the connection drops it, lists as `interaction-required` until the person connects again, and the
  `ConnectionException` the agent gets carries a `Notice` the first time. `Connections` in an agent sends that notice to the
  person with `SendToUserAsync`, so it reaches them through a relay such as Microsoft 365 Copilot's proactive messages.
  `FabrCore:Connections:ReconnectUrl` puts where to reconnect in it.
- `IConnectionService.GetHttpClientAsync` has an overload that takes a `notify` callback, because a client fetches its token as
  it sends. It has a default implementation, so existing implementations still compile.
- `System.Security.Cryptography.Pkcs` is pinned to 9.0.22 beside `Microsoft.Data.SqlClient`, for CVE-2026-84008.

## An agent can act as the person who signed in, in Teams and Copilot

- **Sign-in per agent.** `Microsoft365Copilot:Agents:{n}:SignInConnectionName` names the OAuth connection on that agent's Azure
  Bot. The agent gets its own sign-in handler, and only it declares single sign-on in its app package. Handlers under
  `UserAuthorization:Handlers` still work and are still shared by all agents.
- **The person's token goes to Connections, not to the agent.** After sign-in, `ICopilotUserAssertionSink` hands the token to the
  on-behalf-of connections that allow this agent, so it never goes into a message's args. A connection keeps a token that's more
  than five minutes from expiring, since replacing one clears the tokens made from it. Replace the sink to handle tokens yourself.
- **Connection templates.** `FabrCore:Connections:Templates:{name}` defines a connection once per host. Each person gets their
  own on first use, with `AllowedAgents` given by bare handle, meaning their own agent of that handle. Changing a template ends
  each person's sign-in the next time their connections load, and removing one deletes their tokens at that point. A template only
  allows `AuthorizationCode` or `OnBehalfOf`, and a host with an invalid one doesn't start.
- **Several audiences and issuers.** `ConnectionProfile.AssertionAudiences` and `AssertionIssuers` let a user assertion carry a
  bot's `api://botid-{appId}` audience, or Entra's v1 issuer.
- **No secret.** `FabrCore:ConnectionCredentials:{reference}:ManagedIdentityClientId` signs a connection in with a managed
  identity's token, through a federated credential on the app registration.
- **Undeclared connections.** `Connections.GetAccessTokenAsync("name", ...)` in an agent with no binding for that name now means
  its own principal's connection of that name, so agents a channel created can use one. The connection's `AllowedAgents` still
  decides, so a connection that doesn't allow the agent refuses as before. An agent asking for a name its principal doesn't have
  now gets `not-found` rather than `access-denied`.

## Events can't reach another principal's agent without access

`IFabrCoreAgentService.SendEventAsync` used to publish straight to the stream, skipping the ACL. It now goes through the caller's
principal, as messages do. An event that named the agent event stream outright as its `Namespace` also skipped the check, on all
paths: it's now treated as the default stream. Other namespaces are shared topics and stay unchecked: they reach only the agents
subscribed to them.

A host with no database still doesn't enforce the ACL at all, so **don't keep delegated tokens on one**.

## BREAKING: the Microsoft 365 Copilot add-on exposes a list of agents

`FabrCore.Services.Microsoft365Copilot` used to expose one agent. It now exposes zero or more, each
listed separately in Microsoft 365 Copilot. Microsoft allows at most one bot, and one custom engine
agent, per app manifest, and an Azure Bot resource has one messaging endpoint and one app id, so
each agent has its own Entra app registration, Azure Bot, and app package. One host serves them
all. See the [add-on README](src/FabrCore.Services.Microsoft365Copilot/README.md#exposing-several-agents)
and the [cloud server how-to](docs/cloud-server-microsoft-365-copilot.md).

**This is a breaking configuration change. A host on the old configuration alone does not
start.** With the channel enabled and no `Microsoft365Copilot:Agents` section, the presence of
`Microsoft365Copilot:Agent`, `:MessagesEndpoint`, `:ClientId`, or `:ClientSecret` fails startup
with a message pointing at `Microsoft365Copilot:Agents`, so a host cannot keep answering without
the plugins and tools it used to configure there. When an `Agents` list is present, those four
keys are ignored and a startup warning names them. That lets one published configuration serve
old and new hosts while a cluster is upgraded; remove the old keys once no older host shares the
configuration.

Before:

```json
"Microsoft365Copilot": {
  "TenantId": "<tenant-id>",
  "ClientId": "<bot-client-id>",
  "ClientSecret": "<secret>",
  "MessagesEndpoint": "/api/messages",
  "Agent": {
    "AgentType": "chat-agent",
    "Handle": "copilot",
    "Models": "default",
    "SystemPrompt": "You are a helpful assistant.",
    "Plugins": [ "crm" ]
  }
}
```

After:

```json
"Microsoft365Copilot": {
  "TenantId": "<tenant-id>",
  "Agents": [
    {
      "Name": "assistant",
      "Route": "/api/messages",
      "ClientId": "<bot-client-id>",
      "ClientSecret": "<secret>",
      "AgentType": "chat-agent",
      "Handle": "copilot",
      "Models": "default"
    }
  ]
}
```

Migrating:

- **Move the bot identity and the route into an entry.** `ClientId` and `ClientSecret` become
  `Agents:{n}:ClientId` and `ClientSecret`; `MessagesEndpoint` becomes `Agents:{n}:Route`. `Route`
  defaults to `/api/messages/{Name}`, so set `"Route": "/api/messages"` on the entry whose Azure
  Bot already points there. `TenantId`, `AuthType`, the certificate and federation settings,
  `AuthorityEndpoint`, `WelcomeMessage`, and `Manifest` stay at the top level as defaults, and an
  entry may override them.
- **Keep the handle.** `Handle` now defaults to the entry's `Name`, not to `copilot`. A host that
  relied on the old default must set `"Handle": "copilot"`, or its users reach new agents.
- **Move plugins, tools, the system prompt, and args out.** `Agent:Plugins`, `Tools`,
  `SystemPrompt`, and `Args` are gone. Define them on the agent type or in the blueprint that
  provisions the agent. An agent that already exists for the user under the entry's handle is used
  untouched; a missing one is created from `AgentType` and `Models` only.
- **`Agent:Binding` is gone.** The Copilot channel no longer reads `AgentBindings`. A2A still does.
  Put the binding's agent type and handle on the entry.
- **`SharedAgentHandle` and `AgentPerConversation` are gone.** Agents are per user, under the
  handle the entry names.
- **Each entry needs** a `Name` (letters, digits, `-`, `_`) and an `AgentType`. Names, routes,
  client ids, and manifest names must be unique; a violation fails startup with a message naming
  `Microsoft365Copilot:Agents:{n}:...`. An enabled channel with no entries is valid and maps no
  messaging endpoint.

What else changed:

- **Routing and separation.** One `POST` route per entry. The channel accepts a token issued for
  any configured bot, and each route then requires the token audience to be that entry's
  `ClientId` or one of the host-wide `TokenValidation:Audiences`, answering `403` otherwise.
  Outbound, each bot has its own Agents SDK connection: `ServiceConnection` for the first entry,
  `ServiceConnection-{Name}` for the rest.
- **App packages are per agent.** The developer routes are `/m365copilot/{agent}/manifest.json`
  and `/m365copilot/{agent}/appPackage.zip`; `/manifests/{name}.json` searches all agents. An
  entry's `Manifest` overrides the top-level one. `Manifest:Name` defaults to the top-level name
  with one agent and to the entry's `Name` with several; `Manifest:Id` defaults to the agent's
  `ClientId`.
- **Administration API, version 2.** The status document at
  `/fabrcoreapi/admin/v1/integrations/microsoft365` reports `apiVersion` `"2"`
  (`IntegrationAdministration.Microsoft365ApiVersion`). Its top-level `clientId`, `authType`,
  `messagesEndpoint`, `agentBinding`, `agentType`, `agentHandle`, `sharedAgentHandle`,
  `manifestId`, `manifestName`, and `manifestVersion` are replaced by `agents`, a list of
  `Microsoft365IntegrationAgent`. The package routes are now
  `/integrations/microsoft365/agents/{name}/manifest` and `/agents/{name}/app-package`, with `404`
  `agent-not-found` for an unknown name. The `agent-type-registered` and `bot-service-credential`
  diagnostics cover every agent and name the one that fails.
- **Capabilities.** The `microsoft365-copilot` service reports `ApiVersion` `"2"`, gains the
  `multi-agent` feature, and loses `agent-binding`. The heartbeat gains `m365copilot.agents`, the
  number of exposed agents.
- **Applied-settings report.** The `Microsoft365Copilot:ClientId`, `:MessagesEndpoint`, and
  `:Agent:Binding` rows are gone. Each agent adds `Microsoft365Copilot:Agents:{i}:Name`, `Route`,
  `ClientId`, `AgentType`, and `Handle`.
- **Messages.** Bridged messages carry `Args["Microsoft365Copilot:Agent"]`, the name of the entry
  they arrived through.
- **A cloud server publishes** `Microsoft365Copilot:Agents:{i}:*` instead of `AgentBindings:*` with
  `Microsoft365Copilot:Agent:Binding` and a top-level `ClientId` and `ClientSecret`. During an
  upgrade it can publish both: a new host reads the list and ignores the single-agent keys with a
  warning, and an older host reads the single-agent keys and ignores the list. A host older than
  the list has no `m365copilot.agents` heartbeat flag. Upgrade the cloud server first and
  republish, then upgrade the hosts, then stop publishing the single-agent keys.

Known limits with several agents:

- User authorization (SSO) handlers are configured once and shared. An Azure Bot OAuth connection
  belongs to one bot registration, so sign-in works only for the agent whose bot owns it. The host
  logs a warning at startup.
- Proactive conversation endpoints are stored per principal, not per agent.

## Cloud-managed Microsoft 365 Copilot and A2A integrations

A cloud server can now discover, enable, observe, and diagnose the Microsoft 365 Copilot channel,
the A2A endpoint, Connections, and remote agents through the open protocol. See the
[integration guide](docs/microsoft-365-copilot-native-integration.md), the
[plan](docs/cloud-managed-copilot-integrations-plan.md), and the
[cloud server how-to](docs/cloud-server-microsoft-365-copilot.md).

- **Capability advertisement.** Add-ons implement `IFabrCoreCapabilityContributor`
  (`FabrCore.Core`) to add services to `/fabrcoreapi/capabilities` and flags to the cloud
  heartbeat. The host lists an `a2a` service, the Copilot add-on `microsoft365-copilot`, and remote
  agents `remote-agents`. The heartbeat gains `a2a`, `m365copilot`, `m365copilot.enabled`,
  `remote-agents`, and `remote-agents.enabled`.
- **Configuration-bound enablement.** `AddFabrCoreConnections(services, configuration)` binds
  `FabrCore:Connections`, and `AddFabrCoreRemoteAgents(services, configuration)` reads
  `FabrCore:RemoteAgents`. An optional delegate runs last, so code wins. Both sections are in the
  settings catalog as restart-required.
- **Applied-settings reporting.** The configuration-state report carries the settings the Copilot
  channel and A2A actually run with. `RuntimeSettingObservation.DefaultValue` lets a contributor
  state its default, so an unset key is reported as `code-default` instead of as a code override.
- **Integrations administration API.** `GET /fabrcoreapi/admin/v1/integrations/a2a` and
  `/integrations/microsoft365` return configuration and named posture findings.
  `/integrations/microsoft365/agents/{name}/manifest` and `/agents/{name}/app-package` serve each
  agent's generated package to authenticated administrators, and
  `POST /integrations/microsoft365/diagnostics` checks the agent types and the bot credentials. No route returns a credential. Contracts are in
  `FabrCore.Core.CloudServer`.

### Behavior changes to review

- **The capability document always lists `a2a`.** A2A is part of the host, so the service is
  present with `available: false` when `A2A:Enabled` is false. A console that treats every listed
  service as working must start honoring `available`.
- **`AddMicrosoft365Copilot()` no longer throws on an unconfigured host.** With no
  `Microsoft365Copilot` section and no delegate, the channel starts off and reports why. A host
  that relied on that startup failure to catch a missing configuration file should check
  `GET /integrations/microsoft365` or the `m365copilot.enabled` heartbeat flag instead. A section or
  delegate that is present but incomplete still fails startup.
- **`UseMicrosoft365Copilot()` maps administration routes while the channel is off.** They require
  the `FabrCoreAdmin` policy and return status, never content.
- **Remote agents register a capability contributor even when disabled.** Nothing else is
  registered while disabled, and the agent still refuses to run.
- **A2A reports more settings.** `A2A:Authentication:Mode`, `A2A:Principal:Strategy`, and
  `A2A:PublicBaseUrl` are in the configuration-state report. While A2A is off they have
  `appliedKnown: false`.

# FabrCore 2.0.0

These release notes describe the 2.0 release relative to `v1.8.1`, including the final
2.0 package, protocol, and configuration changes. Features already available in 1.8, such as
the harness, private specialists, Surface squads, WebSocket v2, and built-in A2A hosting,
remain part of the platform. Earlier history is available in Git and
[historical release documentation](docs/releases).

FabrCore 2.0 simplifies hosting around two modes: a standalone, trusted workspace with no
database, and a SQL-enabled host with persistent runtime state, enforced ACL, Memory,
GraphRAG, and durable operational stores. It also adds optional connections, remote agents,
cloud administration, runtime configuration reporting, and C# scripting. This is a breaking
package, configuration, and A2A protocol release.

## Highlights

- Added Orleans RPC contract build checks, persisted-JSON compatibility tests, Orleans telemetry,
  and opt-in SQL streams using the Orleans 10.3.1-alpha.1 provider. See the
  [Orleans adoption guide](docs/orleans-10.3-adoption.md) for migration and client configuration.
- Consolidated SQL Server, Memory, GraphRAG, and service contracts into Host, Core, and SDK.
- Added explicit standalone/SQL behavior, relational ACL storage, and ACL migration tooling.
- Upgraded inbound A2A to 1.0 (specification release 1.0.1), with shared channel-agent bindings
  and optional canonical Entra identity for Teams, Microsoft 365 Copilot, and A2A.
- Added durable SQL task snapshots, audit records, and execution evidence.
- Added optional principal-owned connections, authenticated MCP, encrypted authorization
  handoffs, and handle-addressable Work IQ and Copilot Studio agents.
- Added agent/blueprint administration, diagnostic conversations, paged monitoring, optional
  SQL monitoring, and evidence exports through vendor-neutral administration APIs.
- Added desired/resolved/applied runtime configuration reports, named code rules, previews,
  and a reference cloud server for independent implementations.
- Added `FabrCore.Scripting` for reusable C# plugins with developer-selected NuGet packages
  and a fresh worker process per execution.
- Updated Microsoft Agent Framework from 1.19.0 at `v1.8.1` to 1.20.0 and corrected both
  per-model-call context compaction and durable conversation compaction.
- Expanded Memory and GraphRAG ingestion, retrieval controls, and evaluation workflows.
- Improved model configuration, assembly discovery, Microsoft 365 delivery, and release automation.

## Breaking changes and upgrade

### Replace retired package references

| Retired package | 2.0 location |
| --- | --- |
| `FabrCore.Services.Contracts` | Shared contracts in `FabrCore.Core` |
| `FabrCore.Services.Memory` | Implementation in `FabrCore.Host`; contracts in Core; remote clients in SDK |
| `FabrCore.Services.GraphRag` | Implementation in `FabrCore.Host`; shared contracts in Core |
| `FabrCore.Host.SqlServer` | SQL Server provider in `FabrCore.Host` |

There are no forwarding packages. Update project references and rebuild consumers whose
types moved assemblies. Remove the former manual Memory/GraphRAG service registrations;
`AddFabrCoreServer` registers the integrated features according to the selected database mode.
Agent class libraries can reference SDK without taking a SQL implementation dependency.

Use the same 2.0.0 version for all FabrCore package references and rebuild applications and
direct Orleans clients together. The [README package table](README.md#packages) lists the
thirteen published packages, including the optional connection, remote-agent, and scripting packages.

### Update A2A clients and review channel identity

The host now supports **A2A 1.0 only**; A2A 0.3 clients must be updated. Calls require
`A2A-Version: 1.0` (discovery cards do not). JSON-RPC uses `SendMessage`,
`SendStreamingMessage`, `GetTask`, `ListTasks`, `CancelTask`, and `SubscribeToTask`.
REST paths are directly under `/a2a/{agent}`, without the previous `/v1` prefix. Cards
advertise `supportedInterfaces`; parts, role/state names, and response/stream wrappers use
the 1.0 format. Missing or unsupported call versions are rejected.

`CanonicalEntra` principal resolution and named `AgentBindings` let Teams/Microsoft 365
and A2A address the same user's agent. This is opt-in: existing strategy defaults remain,
and changing strategy does not migrate existing principal or agent state. Cross-channel user
continuity requires validated delegated user identity; application credentials alone do not
identify the person chatting. See [channel identity and wire migration](docs/channel-agent-identity.md).

### Verify existing persisted state

Keep Orleans type-manifest checks enabled and explicitly register application-defined
persisted types when necessary. The `JsonElement` storage converter preserves custom JSON;
it cannot reconstruct data already lost by an earlier serialization. Test an upgrade using
a copy of your deployment's SQL/Azure state and custom payloads. Contract baselines and
synthetic compatibility fixtures do not establish compatibility for every existing client
or stored application type. See [Orleans storage compatibility](docs/orleans-10.3-adoption.md).

### Choose the runtime mode explicitly when upgrading

- **No FabrCore database connection:** the default host is a trusted standalone workspace.
  Cross-principal agent communication does not require ACL grants. Authentication, privileged
  administration authentication, and storage/session ownership checks still apply. APIs using
  forwarded identity headers require the hosting application to authenticate callers and supply
  trusted user handles; ACL enforcement is not authentication. Runtime state,
  conversations, typed storage, delivery checkpoints, and reminders are in memory by default
  and are lost on process restart. SQL-only plugins, agents, and ACL administration are unavailable.
- **`ConnectionStrings:FabrCore` configured:** the host enables SQL Orleans defaults, enforced
  ACL, Memory, GraphRAG, and durable operational stores. Memory remains an explicit per-agent
  plugin/scope choice. A database connection does not attach memory to every agent.

Existing Azure/custom Orleans providers can still be selected explicitly. Orleans storage
selection is separate from enabling the integrated SQL feature set. Host ships SQL assemblies;
standalone startup does not activate SQL services or connect to a database.

### Migrate ACL configuration and data

ACL principals, groups, roles, grants, and their version now live in relational `acl` tables,
independent of the Orleans storage provider. Normal startup rejects JSON ACL seeds/rules.
Use application configuration for database selection and administration authentication;
use the ACL administration API for user ACL data.

For an existing installation:

1. Export ACL data from the old running host with `scripts/Migrate-Acl.ps1 -Mode Export`.
2. Update package references and configure the new host's database and required models.
3. Configure `FabrCore:AdminAuthentication:ApiKey` and initialize the new ACL schema.
4. Import the export with `scripts/Migrate-Acl.ps1 -Mode Import` into a built-in-only target.
5. Validate principal/group membership, grants, readiness, and application access before cutover.

The migration tool preserves identifiers, validates references, imports transactionally, and
refuses to overwrite user-defined ACL data. Legacy `FabrCore:Acl:Seed` configuration is accepted
as migration input, not as ongoing startup configuration. Supply the tool's administration
credential through `FABRCORE_ADMIN_API_KEY`.

See [database modes and migration](docs/database-modes.md) for complete commands, connection
overrides, prerequisites, and deployment behavior.

### Configure protection before enabling connections

Host automatically supplies FabrCore credential protection when the optional connections
service is enabled. Default in-memory standalone hosts use ephemeral keys. SQL persistence
uses an encrypted shared key ring in `fabrOps.DataProtectionKey` and requires a deployment
certificate with its private key, or an explicitly configured shared encrypted provider.
Azure/custom persistence without SQL requires a custom shared provider; there is no silent
ephemeral fallback for durable storage.

Set `FabrCore:DataProtection:CertificatePath` and, when needed, `CertificatePassword` through
protected configuration. Keep the application identity stable across restarts and silos;
retain previous certificates during rotation. Manual-schema installations must apply the
[key-ring migration](docs/migrations/data-protection.sql) before enabling the service.
This protection is separate from application authentication cookies and does not require
adding a login UI. See [connection setup and protection](docs/connections-and-microsoft-integration.md#host-setup).

## Database startup and durable operations

- The feature database must already exist and support the SQL Server 2025 / Azure SQL vector
  and graph schemas. Startup initializes required tables and applies GraphRAG migrations.
  `FabrCore:Database:AutoInitialize=false` validates pre-provisioned schemas instead. Both paths
  validate required tables and columns, graph node/edge kinds, actual 1536-dimensional vector
  columns, and applicable migration versions. Incompatible schemas fail startup with the affected
  object identified; existing data is never silently rebuilt.
- Memory and GraphRAG initialization use a 90-second command timeout for their 60-second schema
  lock waits. Startup cancellation reaches built-in migrations and SQL commands; migration
  transactions roll back on failure and lock cleanup runs independently of cancellation.
  Existing initializer and migration entry points remain available through compatible overloads.
- Memory hot-index writes share the scope mutation lock. Entity updates, deletes, and hot-index
  updates use the existing scope/name/type index to avoid cross-scope heap-scan deadlocks.
  Pre-provisioned databases must retain the enabled `IX_MemoryEntity_Scope_Name_Type` index.
- SQL mode validates required model configuration and credential aliases without paid inference.
  Configure `default` chat and `embeddings`; GraphRAG requires 1536-dimensional embeddings.
  Extraction model resolution uses an explicit override, then `graphrag`, then `default`.
- Optional per-feature connection overrides support existing split databases. Database selection
  requires a restart. Invalid configuration, missing schemas, or failed initialization never
  silently downgrade a SQL host to standalone mode.
- Readiness checks include ACL initialization and feature database connectivity. ACL evaluation
  uses immutable cached snapshots; serialized, transactional writes update the version and
  invalidate snapshots through write notifications and refresh behavior.

SQL mode now selects durable defaults for three operational features, separate from ordinary
message/LLM monitoring. Explicit custom providers remain supported.

| Feature | 2.0 SQL behavior |
| --- | --- |
| Security audit | Stable record IDs, conflict detection, filtered cursor pagination, and explicit pruning |
| Verifiable execution | Atomic evidence/signature/public certificate-chain storage, coordinated per-trace sequencing, and immutable retry validation |
| A2A tasks | Durable accepted/working/terminal snapshots, ownership checks, cross-host reads/cancellation, and execution leases that fence stale writers |

The stores use the `fabrOps` schema and do not fall back to in-memory storage on SQL failure.
Audit writes retain their nonthrowing contract and report failures through logging/counters;
there is no automatic retry spool or retention job. Evidence signing must still be enabled
explicitly; SQL persistence alone does not sign records, and private keys are not stored there.

A2A persistence stores task snapshots, not replayable SSE event streams. Interrupted execution
is failed rather than automatically replayed. Terminal task retention defaults to one hour;
active tasks are not evicted by terminal retention.

## Harness, context compaction, and token management

The two compaction layers now have distinct responsibilities: Microsoft Agent Framework
compaction reduces the working context for each model call, while FabrCore compaction creates
and saves a validated handover for older conversation history. Neither requires long-term Memory.

### Per-model-call working context

- Compaction runs inside the function-invocation loop for both harnesses and standard SDK-created
  agents, so tool-heavy turns are checked before subsequent model calls. Recall and other
  invocation-level providers retain their once-per-invocation behavior.
- Older tool results retain a bounded head and tail: the default limit is 2,048 characters at
  50% of the input working set, tightening to 512 at 80%. Full original tool output remains in
  persisted history.
- User text, instructions, assistant prose, handovers, and the latest two interaction groups
  are protected. Tool calls and results preserve their pairing and identifiers.
- `ContextWorkingSetTokens` / `_ContextWorkingSetTokens` can set a smaller working context,
  capped by the physical context window minus output reservation. Protected oversized content
  stops explicitly when it cannot fit; compaction targets are not guaranteed hard caps.
- Transient framework compaction indices reset for each history invocation and are excluded
  from snapshots, preventing stale state after same-length history rewrites.

### Durable conversation history

- Automatic durable compaction uses 70% of a configured input working set, with a 75% fallback
  when that setting is absent. Physical context checks reserve model output space.
- Summarization requires model context metadata, reserves summary output plus headroom, and
  processes complete interaction groups within conservative UTF-8-aware budgets.
- Summary reduction is bounded to eight passes and 64 model calls, with no-progress detection.
  `_CompactionModelConfigName` or `CompactionConfig.SummaryModelConfigurationName` can select a
  separate summarization model.
- A single validated history write preserves original instructions, the latest user message,
  and the latest interaction group. Empty, incomplete, length-limited, canceled, oversized,
  nonreducing, malformed-tool, or concurrently stale results leave the original history intact.
- Historical handovers use assistant context rather than system authority. Legacy compaction
  messages are demoted when read.

Token estimation now accounts for UTF-8 content, instructions, tool definitions, and framing.
Harness narration/delegation instructions are leaner. Background-session cleanup cancels local
work and releases resources without recreating evicted state; background waits have a configurable
timeout through `_HarnessBackgroundWaitTimeoutSeconds` (300 seconds by default).

These changes improve budgeting and correctness; they do not establish a universal token-saving
percentage or guarantee semantic summary fidelity. Custom memory-aware compaction callbacks
remain separate opt-in implementations. See [compaction correctness](docs/compaction-correctness.md)
and [harness efficiency](docs/harness-efficiency.md) for safeguards, tests, and tuning limits.

## A2A and channel integration

- Updated the existing built-in endpoints, agent cards, JSON-RPC/HTTP+JSON handling, and SSE
  streams to A2A 1.0, including task listing, version negotiation, and 1.0 response shapes.
- Task access checks include the creating principal, exposed agent, and caller identity,
  including persisted snapshots. Task IDs are server-generated; a new turn uses a new task.
- Shared named bindings align agent configuration across channels. Invocation uses the caller's
  principal grain, stamps the trusted sender, and applies existing cross-principal ACL checks.
- Concurrent provisioning is deduplicated and failed provisioning can be retried.
- Microsoft 365 app packages use manifest 1.25. Attachment-only messages receive an explicit
  explanation; streaming delivers progress and the completed reply, not individual model tokens.
- `FabrCore.Host.Testing` continues to provide in-memory Host/A2A helpers for testing exposure,
  authentication, and routing without a running Orleans silo.

Push notifications and extended cards remain unsupported. Cancellation ends the A2A wait
and updates task state; it does not interrupt work already running inside an agent. See
[A2A hosting](docs/a2a.md) and [channel identity](docs/channel-agent-identity.md) for details.

## Connections and remote agents

- `FabrCore.Connections` supplies provider-neutral contracts, user/admin API clients, and
  client-side handoff encryption. `FabrCore.Services.Connections` adds opt-in profile storage,
  protected authorization, resource token acquisition, endpoints, and blueprint expansion.
- Connections belong to principals. An agent needs both an alias binding and an explicit
  full-handle grant on the profile. Delegated connections require matching ownership;
  application connections can explicitly grant agents owned by another principal.
- Supported flows include user authorization code with PKCE, application client credentials,
  on-behalf-of exchange, and separately enabled Entra Agent ID exchanges. Profiles contain
  credential references; client applications own login, consent, and callback handling.
- SDK HTTP clients renew authorization per request and restrict destinations to the configured
  resource base. HTTP MCP can use the same connection/resource binding. Disconnecting or
  replacing authorization invalidates clients and remote conversation bindings.
- Optional encrypted client handoffs use single-use challenges and validated user proof to
  carry authorization operations through a cloud broker without plaintext codes or assertions.
- `FabrCore.Services.RemoteAgents` exposes Work IQ A2A and Copilot Studio conversations as
  ordinary FabrCore handles, restricted to the owning principal. Conversation/task state uses
  agent storage. Work IQ supports streaming progress, structured artifacts, and task status,
  resume, and cancel operations; Copilot Studio uses its client SDK.
- The `connectedAgents` blueprint extension reuses connection bindings without embedding
  credentials or performing consent/provisioning during preview.

Connections, remote agents, Entra Agent ID, and encrypted handoffs require their respective
opt-ins. Entra directory provisioning and provider consent remain deployment responsibilities.
The Copilot Studio adapter uses the pinned `1.3.171-beta` client. Protocol and isolation tests
do not replace live tenant validation of login, renewal, consent, and selected remote providers.
See [connections and Microsoft integration](docs/connections-and-microsoft-integration.md).

## Cloud administration, diagnostics, and monitoring

- Added vendor-neutral administration APIs and `FabrCoreAdministrationClient`, with capability
  discovery and an authenticated OpenAPI document. They work directly where enabled or through
  the existing outbound cloud command transport; Forge/Insights is not required.
- Agent management supports configuration, restart/reset, state/thread maintenance, and
  operation receipts. Blueprint management supports conditional writes, validation, expansion
  previews, deployment receipts, selected-agent retries, and definition drift reporting.
- Conditional revisions prevent stale writes. Stable operation IDs expose running, completed,
  failed, or incomplete outcomes so clients can inspect uncertain mutations before retrying.
- Operator-owned diagnostic sessions use a separate transcript and read-only, target-bound
  tools. Production tools, MCP execution, connection access, and state mutations are excluded.
  Explicit test-message/test-event operations still invoke normal agent behavior.
- Added paged principal/ACL administration, filtered monitor queries, cursor/gap reporting,
  bounded payload reads, and immutable chunked evidence exports with verification metadata.
- Optional `FabrCore:Monitoring:Provider=sql` adds queued SQL monitoring, retention, and health
  counters. This is separate from SQL-default audit/evidence stores: ordinary monitoring is
  not automatically made durable by enabling SQL mode. Durability begins after a successful
  flush; saturated queues can drop records and report that loss.

Manual-schema deployments must apply the [monitoring migration](docs/migrations/monitoring.sql)
before selecting SQL monitoring. Observability reports retain provider/source scope and cannot
prove completeness across offline hosts. See [cloud administration](docs/cloud-administration.md)
and the [reference cloud server](samples/FabrCore.ReferenceCloud/README.md).

## C# scripting plugins

The optional `FabrCore.Scripting` package lets developers derive from `CSharpScriptingPluginBase`
and configure exact NuGet versions, imports, instructions, and execution limits. Agents discover
the inherited `GetScriptingEnvironment` and `ExecuteCSharp` tools through the plugin registry.
Each call runs in a fresh .NET process with JSON input, a structured result, bounded console
output, compiler/runtime diagnostics, and optional file artifacts.

Prepared environments cache dependencies and worker assets, without sharing execution state.
Preparation requires the .NET 10 SDK and package access; deployments can prewarm the cache and
disable runtime preparation. Execution requires the .NET 10 runtime on the matching platform.
Timeout/cancellation, output/artifact bounds, and best-effort memory supervision are configurable.
SDK tool resolution now retains disposable configured plugins until proxy teardown.

**The local worker is not a security sandbox.** It runs with the host OS user's permissions;
use external OS/container isolation for untrusted workloads. Package selection is trusted
developer configuration, and timeouts do not undo external side effects. See the
[scripting guide](docs/scripting.md) and [console sample](samples/FabrCore.Scripting.Sample).
The [SampleApp](samples/FabrCore.SampleApp/README.md) also includes a Surface scripting agent
and a deterministic integration test covering its real worker, calculations, and report artifact.

## Memory and GraphRAG

Memory now has explicit lifecycle/context-provider integration through `WithMemory` and
`WithMemoryLifecycle`, stronger scope policies for internal agents, and scope-constrained writes.
Private specialists can use their own memory or read core memory while writing their own scope;
core writes require explicit selection. Candidate handling, correction workflows, and retry
behavior have additional coverage.

Default recall selects headers and loads primary chunks; the hot index uses bounded pointers.
Warm selection defaults to five memories from a scan of up to 200 headers; the hot index defaults
to 20 entries and a 3,000-token budget. Automatic consolidation and summary trees remain off. Semantic/hybrid
retrieval, diversity, chunk/evidence expansion, previews, and planning experiments remain opt-in.
See [Memory release defaults](docs/memory-release-defaults.md) and the
[readiness review](docs/memory-readiness-review.md) before enabling experimental paths.

GraphRAG extraction now separates lossless source sections from overlapping vector chunks,
with configurable batching, input budgets, concurrency, and bounded malformed/truncated-response
retries. Small documents can combine graph extraction and taxonomy classification; larger
documents use graph batches and a separate sampled-source classification pass.

Additional improvements include optional structured JSON-schema output, relationship guidance,
evidence quotes and source-span provenance, endpoint repair, instruction-hash tracking, and
ingestion/extraction performance metrics. Schema migrations accompany the new persisted metadata.
Memory and GraphRAG evaluation workflows now support more detailed baseline, cost, fidelity,
relationship-direction, conditional-policy, and provenance checks. Live quality results still
depend on the selected model, corpus, and enabled options.

## Configuration and discovery

- Application/reference assembly discovery avoids missing agents and tools in deployed builds.
  `RegistryAssemblies` provides an explicit registry override; `AdditionalAssemblies` extends discovery.
- Local model configuration resolves through `IFabrCoreModelConfigurationResolver` and the
  configuration store, avoiding authenticated loopback HTTP. Remote model configuration endpoints
  remain protected, with redirects disabled on the resolver client.
- Cloud Server configuration includes bootstrap/provider/policy support, a settings catalog,
  live-versus-restart-required behavior, and last-known-good/readiness handling. Long polling has
  isolated HTTP resilience behavior. Cloud Server and Forge remain optional.
- Runtime reports distinguish cloud-desired values, resolved configuration, and values observed
  in supported providers/options consumers. Reports include source/rule information, process
  identity, sequence, rejected revisions, verification status, and pending restart.
- `FabrCoreServerOptions.ConfigureRuntime` registers named pure rules with defaults, overrides,
  and final-value constraints. Standard environment/command-line inputs retain final precedence;
  competing code owners are rejected. Rules run during registration, cloud refresh, and preview.
- The `configuration-state: 1` capability, heartbeat reports, and settings state/preview endpoints
  are available to independent cloud servers. Preview resolves a candidate without applying it
  or replaying arbitrary startup callbacks. Reports are bounded and redact secrets.
- The reference server demonstrates report ingestion, inspection, and eligible applied-value
  adoption into a draft. Reports never rewrite desired settings automatically; preview does not
  promise universal application, rollback, or storage migration. The fixture is single-process
  and is not a durable production broker.

See [configuration reconciliation](docs/cloud-configuration-reconciliation.md) and the
[open wire contract](docs/cloud-configuration-state-protocol.md) for implementation boundaries.

## Builds, packaging, and validation

- `builds/Projects.psd1` is the shared inventory for thirteen supported packages and test projects.
  Build, pack, and tag publishing use that inventory, including both VSTest and
  Microsoft.Testing.Platform projects.
- Deterministic tests are separated from SQL integration tests and live evaluations. SQL/evaluation
  scripts resolve paths independently of the caller's working directory and restore environment settings.
- Release previews avoid repository mutations. Real releases require the expected branch and a clean
  tree, use fast-forward-only updates, and fail before publishing when validation fails.
- NuGet publishing reads `NUGET_API_KEY`; release workflows validate stable tags and run tests before
  publishing. Local package creation and push previews use the same supported package list.
- Explicit `-Version` selects the exact build/package set. Automatic local versions advance beyond
  stable tags and the local feed; push rejects incomplete sets. `Pack-Local.ps1` skips tests, and
  `Push-NuGet.ps1` pushes then immediately unlists packages. Public stable releases use the tag workflow.
- Local validation commands cover isolated SQL-mode/Orleans streaming tests, deterministic
  Memory/GraphRAG SQL integration suites, real scripting workers and documentation links.
  Scripting integration requires SDK/package access and is excluded from the offline filter.
  Paid model evaluations remain separate.
- Package smoke tests restore the produced packages with a fresh cache, verify package identities
  and internal dependencies, compile README examples, and exercise standalone/SQL startup,
  readiness, agent discovery, and storage across SQL host restart.
- Run Release-Develop, then Major/Minor/Patch. One tag-triggered GitHub job builds, runs offline
  tests, packs and publishes to NuGet.org. There are no separate branch/PR validation workflows
  or prerequisite validation jobs.
- The SDK is pinned by `global.json` with patch roll-forward. MinVer is centralized at 8.0.0;
  evaluation dependencies are pinned and MSTest SDK/runner versions are aligned. The Aspire sample
  uses matching AppHost SDK/package versions and its CLI bundle.
- Shipped/unshipped public API baselines cover the published packages alongside Orleans RPC contract
  checks. Public API changes require an explicit baseline update and compatibility review.

Validation commands, prerequisites, and report locations are documented in
[build instructions](builds/README.md). Passing counts belong to individual runs; these notes do
not claim that live provider evaluations ran as part of release validation.

The source targets .NET 10, Orleans 10.3.1, and Microsoft Agent Framework 1.20.0.
See [build and release instructions](builds/README.md) for reproducible commands.
