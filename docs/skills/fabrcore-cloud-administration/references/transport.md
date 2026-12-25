# FabrCore Cloud Server Protocol (configuration v1 + remote administration v2)

The **Cloud Server** feature lets a FabrCore host pull its model/API-key configuration (the
`fabrcore.json` payload) from a remote server instead of the local file, and report periodic
heartbeats. This document is the vendor-neutral wire specification: anyone can implement the
server side. Vulcan365 Insights is the first-party implementation; a host configured with a
different conforming server behaves identically.

Protocol constants and DTOs ship in the `FabrCore.Core` NuGet package under
`FabrCore.Core.CloudServer` (`CloudServerProtocol`, `CloudConfigurationEnvelope`,
`CloudHeartbeatRequest`, `CloudHeartbeatResponse`, `CloudConfigurationState`, `CloudRuntimeSetting`). Server implementations may reference the
package or implement the JSON contract directly.

FabrCore 2.0 includes the [administration API](administration.md) for ACLs,
blueprints, agents, isolated diagnostic sessions, monitoring and evidence exports.
These capabilities use the existing outbound HTTP connection; cloud WebSockets
and diagnostic token streaming are deferred. Existing audit APIs are unchanged.

## Host configuration

The host enables the feature purely through `appsettings.json` — no `fabrcore.json` needed:

```json
{
  "FabrCore": {
    "HostUrl": "https://agents.example.com",
    "CloudServer": {
      "Enabled": true,
      "Url": "https://forge.vulcan365.ai",
      "ApiKey": "<per-cluster API key>",
      "ClusterId": null,
      "Environment": null,
      "Settings": { "Enabled": true }
    },
    "RemoteAdministration": {
      "Enabled": true,
      "PollWait": "00:00:20"
    }
  }
}
```

- `Url` defaults to the hosted Forge endpoint and is overridable for self-hosted servers.
- `ClusterId` defaults to the Orleans `ClusterOptions.ClusterId`.
- `Environment` defaults to `IHostEnvironment.EnvironmentName` (`ASPNETCORE_ENVIRONMENT`).
- Securing `ApiKey` (user secrets, environment variables, vault-backed configuration
  providers) is the operator's responsibility.
- Remote administration is disabled by default;
  `"RemoteAdministration": { "Enabled": true }` enables it. The dispatcher uses the existing
  `FabrCore:CloudServer:ApiKey`; there is no separate remote-administration credential.
  `PollWait` and `MaxBodyBytes` are optional tuning values.
- Remote administration requires `FabrCore:CloudServer:Enabled` to be true. A host cannot enable
  remote administration without also enabling its Cloud Server connection.
- `FabrCore:HostUrl` is the only remote-administration target. It must be an absolute http(s)
  URL reachable from the host process, and requests outside `/fabrcoreapi/` are rejected. The
  host logs a startup warning for a non-loopback URL because the Cloud Server API key then
  traverses the network.

See the `fabrcore-server` skill for the full option list (refresh interval, disk cache,
startup failure behavior, heartbeat settings).

## Conventions

- All endpoints are relative to the configured base URL.
- All JSON — requests and responses, including the nested configuration payload — is
  **camelCase** (`System.Text.Json` web defaults). Hosts parse case-insensitively.
- Paths are versioned (`/fabrcore-cloud/v1/...`). Breaking changes get a new path version;
  additive changes bump the envelope `schemaVersion`.
- A host rejects envelopes whose `schemaVersion` is greater than the version it supports and
  keeps its last-known-good configuration.

### Authentication headers (both endpoints)

| Header | Value |
|---|---|
| `Authorization` | `Bearer {apiKey}` — per-cluster API key issued by the server |
| `X-FabrCore-Cluster-Id` | The cluster identifier known to the server |
| `X-FabrCore-Environment` | The host's environment name, e.g. `Production` |

Servers should return identical `401` bodies for unknown clusters and invalid keys (no
enumeration oracle), and `403` for suspended tenants/clusters.

## GET /fabrcore-cloud/v1/configuration

Returns the **effective configuration** for the requesting cluster and environment. Servers
supporting appsettings-style layering merge a base document with an environment overlay; how
(and whether) a server layers configuration is a server-side concern — hosts always receive
the final result. An unknown environment is not an error: serve the base configuration (the
same semantics as a missing `appsettings.{Env}.json`).

Request headers: the auth headers above, plus optional `If-None-Match: "{configurationVersion}"`.

| Status | Meaning |
|---|---|
| `200` | Envelope below; `ETag` response header set to `"{configurationVersion}"` |
| `304` | Configuration unchanged — host keeps its current snapshot |
| `401` / `403` | Bad/revoked key or suspended tenant — host keeps last-known-good and backs off |
| `404` | No configuration published for this cluster |

Response envelope:

```json
{
  "schemaVersion": 1,
  "configurationVersion": "5b3e…9c (opaque server-defined string; doubles as the ETag)",
  "issuedAt": "2026-07-23T18:00:00Z",
  "configuration": {
    "modelConfigurations": [
      {
        "name": "default",
        "provider": "OpenAI",
        "uri": "https://api.openai.com/v1",
        "model": "gpt-5",
        "apiKeyAlias": "openai",
        "timeoutSeconds": 60,
        "maxOutputTokens": null,
        "reasoningEffort": null
      }
    ],
    "apiKeys": [
      { "alias": "openai", "value": "sk-…" }
    ]
  },
  "settings": null,
  "blueprints": [
    {
      "principalId": "operations",
      "applyOnRefresh": true,
      "blueprint": {
        "name": "ops-agents",
        "version": "7",
        "agents": [],
        "squads": []
      }
    }
  ]
}
```

- `configuration` is exactly the `FabrCore.Core.FabrCoreConfiguration` shape (all
  `ModelConfiguration` tuning fields are supported; the example above is abbreviated).
  A model with `"authentication": "ManagedIdentity"` (hosts after v2.2.5) uses the host's own Azure identity and must omit
  `apiKeyAlias`; `managedIdentityClientId` optionally selects a user-assigned identity. Older hosts reject a model that
  has no `apiKeyAlias`, so upgrade every host in the cluster before publishing one.
- `settings` is an optional map of flat IConfiguration keys (for example
  `"FabrCore:Host:WebSocketPath": "/ws"`) that the host layers into its own configuration. It is
  optional in both directions: a server may omit it, and a host may decline to consume it
  (`FabrCore:CloudServer:Settings:Enabled: false`). See
  [Cloud-delivered settings](#cloud-delivered-settings) below.
- `blueprints` is an optional list of principal-scoped canonical `FabrCoreBlueprint`
  deployments. On a new configuration version the host stores each blueprint and, when
  `applyOnRefresh` is true, applies it through the same host-side expander pipeline used by
  `/fabrcoreapi/Blueprint`. This is the fleet rollout path; omitting the field is backward
  compatible.
- `configurationVersion` must change whenever the effective configuration changes — including
  when only an environment overlay changed. A content hash of the merged document is a good
  implementation.

## Cloud-delivered settings

A host that consumes `settings` layers the map into its own `IConfiguration`, which lets a server
manage far more than model configuration — Orleans clustering, connection strings, access control,
timeouts, add-on channel configuration. This is what makes provisioning a new host a matter of
supplying one API key.

Three rules govern it. All are host-side obligations; a server needs only to publish the map.

### Precedence

The cloud layer sits **above `appsettings*.json` and below environment variables and command-line
arguments**:

```
appsettings.json  <  appsettings.{Environment}.json  <  cloud settings  <  environment variables  <  command line  <  host database
```

Central configuration therefore beats a stale file on the machine, while an operator keeps a local
override that does not depend on reaching the server — which matters precisely when the thing being
corrected is a bad publish.

The host's own database (`FabrCore:HostDatabase`, see [database modes](https://github.com/vulcan365/FabrCore/blob/main/docs/database-modes.md#the-hosts-own-database))
sits on top. When a host sets it, the connection strings, Orleans clustering mode, Orleans connections
and `FabrCore:Database` connection names it covers ignore whatever a server sends, even under a
different key. The runtime report shows those keys with source `host`.

### Keys a server may never set

A host **must** refuse these, whatever a server sends, and should log each refusal:

| Key or section | Reason |
|---|---|
| `FabrCore:CloudServer` | Owns enrollment. A server that could rewrite its own URL, key, or `Enabled` flag could orphan or redirect an entire fleet with no local way back. |
| `FabrCore:RemoteAdministration` | Owns the outbound recovery channel. |
| `FabrCore:HostUrl` | The connect channel dispatches admin requests to this address, so a remotely settable value is an SSRF pivot. |
| `FabrCore:HostDatabase` | The database the host is given where it runs. It outranks what a server sends, so a publish meant for another host can't move this one's data. |

A host should also bound the payload (key count and total size) and reject malformed keys, rather
than trusting a server to be well-behaved.

### Timing, and settings that need a restart

Settings are fetched **during host construction**, before clustering and connection strings are
read, so a provisioning-critical value arrives in time to be used. That fetch is best-effort: if
the server is unreachable the host falls back to its last-known-good cache, and failing that
continues with local configuration — the ordinary startup path then applies
`StartupFailureBehavior` as usual.

Most host options are captured once at startup and cannot observe a later change. When a refresh
delivers a value that differs from the one the process started with, and its consumers cannot pick
the change up, the host does **not** pretend the change took effect: it keeps serving the startup
value and reports the key in `pendingRestartSettings` on the next heartbeat. Hosts never restart
themselves; when to restart is the operator's decision.

A host that consumes settings advertises `"config.settings": "1"` in its heartbeat capabilities, so
a server can tell whether publishing them will have any effect.

## POST /fabrcore-cloud/v1/heartbeat

Sent periodically by **each host instance** (one heartbeat per silo — `hostInstanceId`
disambiguates; servers see N heartbeats for an N-silo cluster). Heartbeat failures are never
fatal on the host: log-and-continue.

Request body:

```json
{
  "schemaVersion": 1,
  "clusterId": "my-cluster",
  "environment": "Production",
  "serviceId": "fabrcore-service",
  "hostInstanceId": "HOSTNAME:3f2a…",
  "hostVersion": "1.3.0",
  "appliedConfigurationVersion": "5b3e…9c",
  "appliedSettingsVersion": "5b3e…9c",
  "pendingRestartSettings": ["FabrCore:Orleans:ClusterId"],
  "activeGatewayCount": 2,
  "capabilities": {
    "host": "1.5.0",
    "config.settings": "1",
    "memory.admin": "1",
    "graphrag.admin": "1",
    "blueprint.squads": "1"
  },
  "timestamp": "2026-07-23T18:00:00Z"
}
```

`appliedSettingsVersion` and `pendingRestartSettings` are additive and present only when the host
consumes cloud settings. `pendingRestartSettings` lists keys whose published value is stored but not
yet in effect, so a server can show an operator that a change is waiting on a restart rather than
silently failing. Both are omitted when empty.

`capabilities` is an additive service/API-version map. Forge uses it to avoid rendering
features a cluster does not have. Authenticated operators can obtain the richer feature
document directly from `GET /fabrcoreapi/capabilities`.

Hosts advertising `"configuration-state": "1"` also send an optional `configurationState`
object with desired/resolved/applied observations. This is an additive heartbeat-v1 extension,
not an Insights-specific API. See [the configuration-state wire contract](https://github.com/vulcan365/FabrCore/blob/main/docs/cloud-configuration-state-protocol.md)
for field semantics, validation, per-process ordering, preview, and selective adoption. A
schema example or the older configuration-only catalog is never proof of applied runtime state.
For these hosts, pending restart is based on known applied values versus host-resolved values;
a cloud value masked by code does not itself imply a restart.

Response — `200` with an optional body; an empty object (or empty body) is valid:

```json
{
  "refreshRequested": true,
  "latestConfigurationVersion": "7a1d…4e"
}
```

- `refreshRequested: true` makes the host fetch configuration immediately instead of waiting
  for its next scheduled refresh. This is the deliberate seam for near-real-time config push
  without a persistent connection.
- `latestConfigurationVersion` lets hosts (and operators reading logs) detect staleness from
  the heartbeat alone.
- Future protocol versions may add response members (for example a command list) additively.
  Hosts ignore unknown members.

## Outbound remote administration channel (v2)

The optional connect channel lets a hosted console administer a cluster without exposing
inbound network ports. Every network connection originates at the FabrCore host:

1. Forge (or another server implementation) durably queues an admin request.
2. A cluster silo receives it through a long poll.
3. The silo validates the command, sends it to the `/fabrcoreapi/` endpoint at the required
   `FabrCore:HostUrl` using `FabrCore:CloudServer:ApiKey`, and captures the response.
4. The silo posts that response back to the server. The server completes the waiting console
   request.

The cluster API key and standard cluster/environment headers authenticate both v2 endpoints.

### GET /fabrcore-cloud/v2/connect

Query parameters:

- `waitSeconds`: requested long-poll duration, from 1 to 25 seconds.
- `hostInstanceId`: the polling silo identifier used for command leasing and diagnostics.

Returns `204` when no command arrives during the poll, or `200` with:

```json
{
  "commandId": "3f84f4fc-9cb8-4f68-a6ab-c8e41f840a6e",
  "method": "GET",
  "pathAndQuery": "/fabrcoreapi/capabilities",
  "headers": {
    "accept": ["application/json"],
    "x-user-handle": ["operator@example.com"]
  },
  "body": null,
  "expiresAt": "2026-07-29T18:00:45Z"
}
```

`204 No Content` after the requested wait is a normal empty-queue result. It is not a failed
connection and must not be logged or retried as an exception.

### Connect timeout and retry requirements

The connect request is an intentional long poll. A host's effective per-attempt timeout must
therefore be **strictly greater** than the server hold duration. The FabrCore host uses the
effective `PollWait` (default 20 seconds, constrained by the protocol to 1–25 seconds) plus a
10-second response/transport buffer. With defaults, the server holds for up to 20 seconds and
the host attempt timeout is 30 seconds.

The connect transport is isolated from application-wide `HttpClient` policies. In particular,
Aspire's standard HTTP resilience handler has a default 10-second attempt timeout and must not
wrap this long poll. The host performs at most three sequential attempts for DNS, TLS,
transport, HTTP 408/429, and 5xx failures. It never starts the next attempt until the preceding
request has completed or cancellation has unwound. One `CloudServerApiClient` permits only one
active connect poll; a multi-silo cluster can intentionally have one poll per host instance,
with Forge's durable lease preventing duplicate command execution.

Caller or host-shutdown cancellation is terminal and is not retried. An empty poll is logged at
Debug with outcome `empty`; delivery uses outcome `delivered`; cancellation uses `cancelled`;
and retries identify the endpoint, configured and effective poll duration, effective attempt
timeout, next attempt, HTTP status or exception category, and elapsed time. Genuine terminal
failures remain Warning-level and retain their exception details.

#### Workaround for affected hosts

Connect-channel hosts built from the initial v2 implementation (FabrCore 1.5.0 through the
1.7.1 local builds) can inherit a 10-second app-wide attempt timeout. Until upgrading to a
package containing the dedicated connect transport, use one of these mitigations:

1. Set `FabrCore:RemoteAdministration:PollWait` to `00:00:05`. This lets Forge return an empty
   `204` comfortably before a 10-second attempt timeout. It increases empty-poll traffic but
   does not affect heartbeat or agent execution.
2. If the application owns its global resilience configuration, set its attempt timeout above
   `PollWait` plus transport margin (30 seconds or more for the default 20-second poll). This
   changes the policy for every client using that default, so the shorter `PollWait` is the
   narrower operational workaround.
3. Disable `FabrCore:RemoteAdministration:Enabled` when the outbound administration channel is
   not required. Cloud configuration refresh and heartbeat remain separate features.

Normative host safety rules:

- Only `GET`, `POST`, `PUT`, `PATCH`, and `DELETE` are accepted.
- `pathAndQuery` must begin with `/fabrcoreapi/`; absolute URLs, scheme-relative URLs, and
  backslashes are rejected.
- `Authorization`, `Host`, and `Content-Length` from the command are discarded. The host sets
  its own `FabrCore:CloudServer:ApiKey` bearer token.
- Request and response bodies are bounded by `RemoteAdministration:MaxBodyBytes`.
- Expired commands are not executed.

### POST /fabrcore-cloud/v2/connect/{commandId}/response

The cluster returns:

```json
{
  "commandId": "3f84f4fc-9cb8-4f68-a6ab-c8e41f840a6e",
  "statusCode": 200,
  "headers": {
    "content-type": ["application/json"]
  },
  "body": "eyJzZXJ2aWNlcyI6W119",
  "error": null
}
```

`body` is a JSON base64 string because the channel also supports multipart uploads and other
binary admin payloads. Servers must bind a response to the authenticated cluster and command
id, accept at most one completion, expire abandoned commands, and use a durable/distributed
lease when more than one server replica can answer long polls.

## Managing Microsoft 365 Copilot and A2A integrations

A server can discover, enable, observe, and diagnose a host's Microsoft 365 Copilot channel, its
A2A endpoint, Connections, and remote agents using only what this document already defines:
heartbeat capabilities, the `settings` map, the configuration-state report, and administration
requests over the connect channel. Nothing here is specific to one server. The worked procedure,
with captured responses, is in the
[cloud server how-to](https://github.com/vulcan365/FabrCore/blob/main/docs/cloud-server-microsoft-365-copilot.md).

### Discovery

Two additive sources. Use the heartbeat flags to decide what to offer for a cluster without calling
it; use the capability document for detail.

Heartbeat `capabilities` flags:

| Flag | Present when | Value |
|---|---|---|
| `a2a` | A2A is enabled | The A2A wire version, `"1.0"` |
| `m365copilot` | The Copilot add-on is installed | `"1"` |
| `m365copilot.enabled` | The Copilot add-on is installed | `"true"` or `"false"` |
| `m365copilot.agents` | The Copilot add-on is installed and takes the `Microsoft365Copilot:Agents` list | The number of agents the channel exposes, for example `"2"`; `"0"` while the channel is off |
| `remote-agents` | The remote-agents package is registered | `"1"` |
| `remote-agents.enabled` | The remote-agents package is registered | `"true"` or `"false"` |
| `connections.admin` | Connections is enabled | `"1"` |

Add-ons contribute their flags through `IFabrCoreCapabilityContributor`
(`FabrCore.Services.Contracts.Capabilities`, in `FabrCore.Core`). A contributed flag never replaces
a key the host set. A server must treat an absent flag as "not installed", not as "disabled".

`GET /fabrcoreapi/capabilities` lists a service for each:

| Service | Listed | `features` |
|---|---|---|
| `a2a` | Always; A2A is part of the host | `status`, `jsonrpc`, `http-json`, `streaming`, `tasks`, `auth-{mode}`, `principal-{strategy}`, `agent-bindings` |
| `microsoft365-copilot` | When the add-on is installed | Always `status`, `app-package`, `diagnostics`, `multi-agent`. When the channel is on: `activity-protocol`, `adaptive-cards`, `principal-{strategy}`, `streaming` unless streaming is turned off, and `proactive`, `sso`, `token-validation-off` when those are configured |
| `remote-agents` | When the package is registered | `work-iq`, `copilot-studio` |
| `connections` | When Connections is enabled | `profiles`, `user-authorization`, `application-credentials`, and `entra-agent-id`, `encrypted-client-handoff` when enabled |

`{mode}` and `{strategy}` are the lower-cased option values, for example `auth-jwtbearer` and
`principal-canonicalentra`.

The `microsoft365-copilot` service reports `apiVersion` `2`
(`IntegrationAdministration.Microsoft365ApiVersion`). `multi-agent` means the add-on exposes a
list of agents, `Microsoft365Copilot:Agents`, each with its own bot registration, messaging route,
and app package, and no longer reads the single-agent keys of version `1`. A version `1` add-on
has neither the feature nor the `m365copilot.agents` flag, lists `agent-binding` when a binding is
configured, and reads only the single-agent keys. Either add-on fails startup when it is given
only the other's keys, and each ignores the other's keys when its own are present, so a server
that manages both publishes both shapes during an upgrade (see *Enablement*).

**A listed service is not necessarily on.** `available` is false and `unavailableReason` says why
when a feature is installed but disabled. A server that lists every service in the document as
working will show A2A as available on every host. Hide or grey out a service whose `available` is
false. `token-validation-off` is a warning, not a feature to advertise: it means the messaging
endpoints accept anonymous requests.

### Enablement

Publish the keys in the `settings` map. The relevant sections are `Microsoft365Copilot`, `A2A`,
`AgentBindings`, `FabrCore:Connections`, and `FabrCore:RemoteAgents`.

- **Every one of these keys is restart-required.** A publish is stored and reported in
  `pendingRestartSettings`; it takes effect when the operator restarts the host.
- A host with the Copilot add-on installed and no `Microsoft365Copilot` configuration starts with
  the channel off. Publishing the section and restarting turns it on; no code change is needed.
- **The Copilot channel exposes a list of agents.** Microsoft allows one bot per app manifest, and
  an Azure Bot resource has one messaging endpoint and one app id, so each agent listed in
  Microsoft 365 Copilot has its own bot registration. Publish one entry per agent as
  `Microsoft365Copilot:Agents:{i}:Name`, `Route`, `ClientId`, `ClientSecret`, `AgentType`,
  `Handle`, `Models`, `Manifest:Name`, `Manifest:Description`, and the other per-agent keys.
  `Name` and `AgentType` are required. `Route` defaults to `/api/messages/{Name}`, `Handle` to
  `Name`, and `Models` to `default`; the top-level `TenantId`, `AuthType`, and `Manifest` values
  are defaults for every entry. Names, routes, client ids, and manifest names must be unique, and
  a violation fails startup with a message naming the `Microsoft365Copilot:Agents:{i}:…` setting.
  An enabled channel with no entries is valid and serves no messaging endpoint.
- **The single-agent Copilot keys are no longer read.** With the channel enabled and no
  `Microsoft365Copilot:Agents` section, the presence of `Microsoft365Copilot:Agent:*`,
  `Microsoft365Copilot:MessagesEndpoint`, or a top-level `Microsoft365Copilot:ClientId` or
  `ClientSecret` fails startup. When an `Agents` list is present they are ignored and a startup
  warning names them.
- **One published configuration can serve old and new hosts.** A server may publish the agent
  list and, beside it, one agent in the single-agent form (`Microsoft365Copilot:ClientId`,
  `ClientSecret`, `Agent:Binding`, and the `AgentBindings:{name}:*` it names). A host with the
  `m365copilot.agents` flag serves the list; a host without it serves that one agent. The safe
  order is: upgrade the server and republish with both shapes, upgrade the hosts, then stop
  publishing the single-agent keys.
- The Copilot channel no longer
  reads `AgentBindings`; A2A still does. An entry names an agent and does not configure it:
  plugins, tools, the system prompt, and args belong to the agent type or to a blueprint. An agent
  that already exists for the user under the entry's handle is used untouched, and a missing one
  is created from `AgentType` and `Models` only.
- `FabrCore:Connections` and `FabrCore:RemoteAgents` take effect only on hosts that register those
  packages with the configuration-bound overloads (`AddFabrCoreConnections(services,
  configuration)` and `AddFabrCoreRemoteAgents(services, configuration)`). A host that registers
  them with a code delegate alone ignores the sections. A code delegate also runs last, so a value
  a host pins in code is not changed by a publish; the configuration-state report shows it as
  `code-or-consumer`.
- The section is `FabrCore:Connections`, not top-level `Connections`. The Microsoft 365 Agents SDK
  owns `Connections`, and the Copilot add-on checks whether that section exists to decide whether
  to supply its own bot connection. Publishing `Connections:*` changes the bot's credentials, not
  the Connections feature.
- **Secrets can be published, with the same exposure as the model API keys.** A server may publish
  `Microsoft365Copilot:Agents:{i}:ClientSecret`, A2A API key values, and
  `FabrCore:ConnectionCredentials:{reference}:Secret` as ordinary settings. The host caches the
  envelope in plaintext (see *Cache* below), so they are then on disk on every silo, exactly as
  `apiKeys` already are. A server that publishes them is responsible for protecting them at rest,
  for rotation, and for tracking expiry. A deployment that wants no secret in the envelope uses a
  secret-free `Microsoft365Copilot:AuthType` (`WorkloadIdentity`, `FederatedCredentials`, a managed
  identity, or a certificate reference) and leaves credentials in host-managed configuration.

### Observation

The [configuration-state report](https://github.com/vulcan365/FabrCore/blob/main/docs/cloud-configuration-state-protocol.md) carries rows for the
settings these features actually run with:

| Keys | Reported by |
|---|---|
| `A2A:Enabled`, `A2A:Discovery:AgentTypes`, `A2A:Authentication:Mode`, `A2A:Principal:Strategy`, `A2A:PublicBaseUrl` | The host |
| `Microsoft365Copilot:Enabled`, `TenantId`, `AuthType`, `TokenValidation:Enabled`, `Principal:Strategy`, `Proactive:Enabled`, `Streaming:Enabled`, `Manifest:PublicHostName` | The Copilot add-on |
| `Microsoft365Copilot:Agents:{i}:Name`, `Route`, `ClientId`, `AgentType`, `Handle`, for each exposed agent, defaults applied | The Copilot add-on |
| `Runtime:Microsoft365Copilot:SingleSignOn`, `Runtime:Microsoft365Copilot:ForwardsUserCredential` | The Copilot add-on |

Read them with these rules:

- A key that is not set anywhere and whose consumer has a default is reported with `source:
  "code-default"` and the default as `resolvedValue`. This is not an override. `code-or-consumer`
  still means startup code changed the value.
- While a channel is off, its rows other than `Enabled` have `appliedKnown: false`. Nothing is
  consuming those settings, so the host does not claim they are applied. Do not render them as
  applied values. The Copilot add-on reports no `Agents:{i}` rows while its channel is off.
- `pendingRestart` is true for a row whose resolved value differs from the applied one. This is how
  a server shows that a published change is waiting on a restart.
- Any key whose name contains `token`, `secret`, `password`, `apikey`, or `connectionstring` is
  reported with `secret: true` and no values. That includes
  `Microsoft365Copilot:TokenValidation:Enabled`, which is not a secret but matches by name. Its
  `pendingRestart` flag is still correct; read its value from the status route or from the
  `token-validation-off` capability feature.
- The two `Runtime:` rows are facts, not settings. They cannot be published or adopted.
  `ForwardsUserCredential: True` means the signed-in user's access token is being copied onto
  agent messages and recorded by the message monitor; treat it as a finding.

### Administration API

All routes are under `/fabrcoreapi/admin/v1/integrations`, use the administration credential, and
are reachable over the connect channel. Contracts are in `FabrCore.Core.CloudServer`
(`IntegrationAdministration`, `Microsoft365IntegrationStatus`, `Microsoft365IntegrationAgent`,
`A2AIntegrationStatus`, `A2AIntegrationAgent`, `IntegrationCheck`, `IntegrationDiagnosticsReport`).

| Method | Path | Served by | Result |
|---|---|---|---|
| GET | `/a2a` | Host | A2A configuration, published agents, and findings |
| GET | `/microsoft365` | Copilot add-on | Channel configuration, the exposed agents, and findings |
| GET | `/microsoft365/agents/{name}/manifest` | Copilot add-on | One agent's generated app manifest, `application/json` |
| GET | `/microsoft365/agents/{name}/app-package` | Copilot add-on | One agent's uploadable package, `application/zip` |
| POST | `/microsoft365/diagnostics` | Copilot add-on | Findings plus live checks |

- The status routes answer `200` whether the feature is on or off. `enabled` and, for the channel,
  `configured` and `disabledReason` describe the state. A `404` on a `/microsoft365` route means
  the add-on is not installed on that host.
- The Microsoft 365 status document has `apiVersion` `2`. Its `agents` array has one item per
  exposed agent: `name`, `messagesEndpoint`, `clientId`, `tenantId`, `authType`, `agentType`,
  `agentHandle`, `manifestId`, `manifestName`, and `manifestVersion`, each with its default
  applied. It replaces the version `1` top-level `clientId`, `authType`, `messagesEndpoint`,
  `agentBinding`, `agentType`, `agentHandle`, `sharedAgentHandle`, `manifestId`, `manifestName`,
  and `manifestVersion`. `agents` is empty while the channel is off or has no agents.
- `{name}` in the package routes is an agent's `name` from that array. There is one package per
  agent. The routes answer `409` with `{ "error", "message" }` while the channel is off
  (`channel-disabled`) or the agent cannot describe itself, for example with no client id
  (`manifest-unavailable`), and `404` with `error: "agent-not-found"` for a name the host does not
  expose. The version `1` routes `/microsoft365/manifest` and `/microsoft365/app-package` are gone.
- Each finding and check is `{ id, status, message }`. `status` is `pass`, `warn`, `fail`, or
  `skipped`; the document's own `status` is the worst of them. Key your own text and severity on
  `id`; `message` is operator-readable English and may be reworded. Ignore unknown ids.
- **No route returns a credential.** A2A API keys are reported by name only. The bot's client
  secret, certificates, and tokens are never included.
- `diagnostics` acquires an Azure Bot Service token with each agent's configured credential, waits
  at most 20 seconds for each, discards the token, and reports whether it arrived. A failure
  reports the exception type and the first line of its message. The `agent-type-registered` and
  `bot-service-credential` checks cover every agent under one id each and name the agent that
  fails. Every run is recorded as a `RemoteAdministration` audit event.
- `diagnostics` proves the host can authenticate **outbound**. It does not prove that Microsoft can
  reach the messaging endpoints. A server that wants that assurance must probe the public URL from
  its own side.
- Send no `X-FabrCore-Admin-Target`, `x-user`, or `x-user-handle` header. These routes describe
  the host; a request carrying a target principal is rejected with `400`.

Over the connect channel the package arrives as the base64 `body` of the command response, with
its `Content-Type`. `Content-Disposition` is not among the headers a host returns, so name the
download yourself. The package is small (a manifest and two icons) and is well inside the default
body limit. The host embeds default icons; a console may replace `color.png` and `outline.png` in
the downloaded zip before handing it to an administrator.

## Host behavior summary (normative for host implementations)

1. **Startup**: fetch configuration before serving traffic (a few quick attempts). On failure,
   fall back to the last-known-good disk cache; with no cache, fail startup (default) or start
   degraded per `StartupFailureBehavior`. A host consuming `settings` performs one earlier,
   best-effort fetch during construction so provisioning-critical keys are in place before they
   are read; that fetch never decides startup failure on its own.
2. **Refresh**: poll with `If-None-Match` at `RefreshInterval` (default 5 minutes),
   exponential backoff on failure, never dropping the last-known-good snapshot.
3. **Cache**: after every successful fetch, persist the envelope to
   `fabrcore.cloud-cache.json` (opt out with `CacheLastKnownGood: false`). The cache stores
   API keys in plaintext — the same exposure profile as `fabrcore.json`.
4. **Blueprint rollout**: on a changed configuration version, store each delivered canonical
   blueprint under its declared principal and apply entries marked `applyOnRefresh`. A failed
   blueprint must be logged without discarding an otherwise valid model configuration.
5. **Settings**: apply the `settings` map subject to the precedence, blocklist and bounds above;
   report applied version and pending-restart keys on the heartbeat; never self-restart.
6. **Key rotation**: servers rotate cluster API keys by allowing multiple active keys per
   cluster; servers rotate *provider* keys by publishing a new configuration version — hosts
   pick it up on the next refresh (or immediately via `refreshRequested`).

## Security notes for server implementers

- Store cluster API keys hashed (they are high-entropy random secrets; a fast hash such as
  SHA-256 with fixed-time comparison is appropriate).
- Configuration bodies contain LLM provider secrets — protect them at rest.
- Return identical error bodies for unknown-cluster vs. bad-key to avoid enumeration.
- Rate-limit heartbeats per key if exposure demands it; hosts default to one per minute per silo.
