# Optional connections and Microsoft integration

FabrCore can run without Microsoft identities, external accounts, or a cloud server.
The new packages add explicit opt-ins:

| Package / option | Responsibility |
| --- | --- |
| `FabrCore.Connections` | Provider-neutral contracts, user/admin API clients, client-side handoff encryption |
| `FabrCore.Services.Connections` / `Enabled` | Principal-owned profiles, protected grants, resource token acquisition, API endpoints, blueprint expansion |
| `EntraAgentIdEnabled` | Separately enabled Entra Agent ID parent/child token exchanges |
| `ClientHandoffEnabled` | Single-use encrypted user authorization through a cloud broker |
| `FabrCore.Services.RemoteAgents` / `Enabled` | Handle-addressable Work IQ A2A and Copilot Studio conversations |

Existing inbound A2A and Microsoft 365 Copilot exposure remain separate opt-ins.
FabrCore adds API endpoints only. Client applications own login, consent, callbacks,
and their user experience. Insights is one possible cloud administration server.

## Host setup

Reference the service packages that the host intends to enable. FabrCore Host now
supplies credential protection automatically when connections are enabled. This
uses the Data Protection cryptographic library, adds no UI, and does not change an
application's authentication-cookie protection.

Leave `FabrCore:DataProtection:Mode` unset to use `Auto`. The built-in host setup
requires no application calls to `AddDataProtection` or `AddFabrCoreDataProtection`
and no `ProtectedKeyRingConfigured` flag. SQL still needs the deployment certificate
described below; FabrCore selects and initializes the key repository automatically.

```csharp
using FabrCore.Host;
using FabrCore.Services.Connections;
using FabrCore.Services.RemoteAgents;

builder.AddFabrCoreServer(new FabrCoreServerOptions {
    AdditionalAssemblies = [typeof(ConnectionsExtensions).Assembly,
                            typeof(RemoteAgent).Assembly]
});
builder.Services.AddFabrCoreConnections(o => {
    o.Enabled = true;
    o.EntraAgentIdEnabled = false;
    o.ClientHandoffEnabled = false;
});
builder.Services.AddFabrCoreRemoteAgents(o => o.Enabled = true);

// Also configure the host's normal user authentication/authorization.
var app = builder.Build();
app.UseFabrCoreServer();
app.MapFabrCoreConnections();
app.Run();
```

### Enabling by configuration

The delegates above decide in code. To let configuration decide instead, so an environment
variable or a cloud server can turn the features on, pass the host configuration:

```csharp
builder.Services.AddFabrCoreConnections(builder.Configuration);
builder.Services.AddFabrCoreRemoteAgents(builder.Configuration);
```

```json
{
  "FabrCore": {
    "Connections": {
      "Enabled": true,
      "EntraAgentIdEnabled": false,
      "ClientHandoffEnabled": false,
      "HandoffAuthority": null,
      "HandoffAudience": null
    },
    "RemoteAgents": { "Enabled": true, "Timeout": "00:02:00" }
  }
}
```

* Both sections are read once, when services are registered. A change needs a restart, and the
  settings catalog reports both as restart-required.
* An optional delegate runs after configuration, so code wins:
  `AddFabrCoreConnections(builder.Configuration, o => o.EntraAgentIdEnabled = false)` keeps Agent ID
  off whatever is published. This is how a host pins a decision that configuration must not
  change.
* A value that cannot be read is an error at startup, not a silent default.
  `FabrCore:RemoteAgents:Enabled` must be `true` or `false`, and `Timeout` a duration greater than
  zero and at most ten minutes.
* The section is `FabrCore:Connections`, **not** top-level `Connections`. The Microsoft 365 Agents
  SDK owns `Connections`, and the Copilot addon checks whether that section exists to decide
  whether to supply its own bot connection. The two never overlap.
* Credentials stay where they were: `FabrCore:ConnectionCredentials:{reference}`. They are a
  separate section and are not part of `FabrCore:Connections`.

Once registered, with either overload, remote agents advertise themselves to management consoles
even while off: the capability document lists a `remote-agents` service with `available: false`,
and the cloud heartbeat carries `remote-agents` and `remote-agents.enabled`. Connections is
different: disabled, it registers nothing at all and is absent from the capability document.

`FabrCore:DataProtection:Mode` defaults to `Auto`:

| Effective persistence | Automatic protection |
| --- | --- |
| Default Localhost with in-memory entities/grains | One singleton ephemeral provider; keys and connection state are lost on restart |
| Integrated SQL database, including explicit Localhost clustering | Encrypted shared key ring in the operational database |
| Orleans-only SqlServer mode | Encrypted shared key ring in `StorageConnectionString`, falling back to `ConnectionString` |
| Azure/custom persistence without SQL | Explicit shared provider required; never silently use ephemeral keys |

For SQL, supply the deployment's key-encryption certificate through protected host
configuration. FabrCore manages the key repository and registration:

```json
{
  "FabrCore": {
    "DataProtection": {
      "ApplicationName": "my-cluster-production",
      "CertificatePath": "/run/secrets/fabrcore-protection.pfx"
    }
  }
}
```

Use `CertificatePassword` from a secret provider if the PFX is password protected.
All silos require the private key. The database stores **encrypted** Data Protection
key XML in `fabrOps.DataProtectionKey`; it does not store the certificate private key.
Default application identity combines Orleans service ID, cluster ID, and host
environment. Set a unique stable `ApplicationName` when sharing a database across
clusters. Changing that name makes previous protected records inaccessible.

The key table is initialized only when protection is activated, using the existing
`FabrCore:Database:AutoInitialize` policy. For manual-schema deployments apply the
[key-ring migration](migrations/data-protection.sql) to the operational database.
Orleans-only SQL uses its `AutoInitDatabase` setting instead. Startup checks key
protection before accepting consent; missing certificates/schema or an unavailable
database cause failure without an ephemeral fallback. Existing cached keys can
continue to protect data during a later database outage.

For certificate rotation, distribute the new PFX to every silo, change
`CertificatePath`, and retain old private keys under
`PreviousCertificates:0:Path` / `PreviousCertificates:0:Password` (and subsequent
indices). Restart hosts to apply changes. Retain old decryption certificates and
key-ring rows while protected records need them; back up both. Switching providers
requires preserving the existing key ring and application identity, not generating
a replacement key ring for existing data. Protect silo-to-silo traffic as well.

An explicitly configured standard Data Protection repository with key encryption
is preserved by `Auto`. For other custom providers, set `Mode=Custom` and register
`IDataProtectionProvider`, or directly register `IFabrCoreDataProtectionProvider`
from `FabrCore.Host.Security`. Custom providers own their persistence/encryption
guarantees. Use this for vault-backed protection or other deployment-specific
stores. `Mode=Ephemeral` is rejected for known durable persistence. The old
`ProtectedKeyRingConfigured` property remains for source compatibility but is no
longer required or treated as proof of a working provider.

Omitting registration or setting `Enabled = false` adds no connection services,
workers, endpoints, or external requests. A disabled profile cannot acquire tokens.
Feature registration is host bootstrap configuration; an administrator cannot
enable Agent ID merely by submitting an agent blueprint.

## Ownership and authorization

A connection is identified by `(ownerPrincipal, name)`. An alias selects a
connection. The profile decides whether the agent can use it. For ordinary aliases
the SDK checks `AgentConfiguration.Args["connections"]` first, then the host's
optional `IConnectionBindingResolver`, then the agent principal's connection of
the same name. The reserved `$agent-identity` always uses the agent's own principal
and bypasses both overrides.

The agent facade constructs `ConnectionCaller` from the host's `GetUserHandle()`
(principal), `GetHandle()` (full handle) and `config.AgentType`. It blocks diagnostic
turns. Keep caller identity, credentials and token retrieval out of model tools.

- `AllowedAgents` lists exact full handles such as `alice:inbox`. Delegated
  connections require the same principal and reject type grants.
- Ordinary application profiles (`ClientCredentials` or `AgentIdApplication`)
  can also grant `AllowedAgentTypes`. Either an exact handle or an exact type
  match suffices. Type grants apply across principals. Restrict who can create
  or configure instances of an allowed type.

Managed Entra identities use the reserved `$agent-identity` alias and an admin-owned
`ManagedAgentIdentity` profile. Two exclusive audiences are supported:

- Exact registrations: `Members` records full handles and registration IDs;
  `AllowedAgents` matches those handles. Recreating a registration removes access.
- Principal and agent type: set `ManagedIdentity.AgentType`, `Shared = true`,
  `AllowedAgentTypes = [type]`, and empty `Members` / `AllowedAgents`. The connection
  owner is the principal. Every current or future registered instance of that type
  under that principal shares one child identity, without membership edits.

Unlike generic application type grants, a managed type binding never crosses
principals. The broker checks the actual host registration and type on each use,
including cached-token access. Duplicate or overlapping enabled managed audiences
are rejected. Changing a binding invalidates its tokens and sessions. Individual
handles remain in resource-call audit evidence; Entra contains only the one child.
This audience mode requires FabrCore 2.2.4 or later.

The default user API resolver maps authenticated Entra `tid` and `oid` through
`EntraPrincipalHandle.Create`. Other client authentication systems register an
`IConnectionPrincipalResolver` which maps **validated** claims to the canonical
FabrCore principal. A connected Google account can belong to that FabrCore
principal without changing its FabrCore ID.

## Profiles and application credentials

Profiles contain metadata and credential references, never secret values. Create
through `FabrCoreConnectionAdministrationClient.SaveAsync(principal, profile, "*")`.
For updates, read `GetAsync` and pass the returned revision. Stale revisions fail
with 412; writes are not automatically retried. Any profile update invalidates
cached authorization and remote conversation bindings.

```csharp
var mail = new ConnectionProfile {
    Name = "mail-service",
    Enabled = true,
    Provider = "microsoft",
    Authentication = ConnectionAuthentication.ClientCredentials,
    Authority = $"https://login.microsoftonline.com/{tenantId}/v2.0",
    ClientId = appRegistrationClientId,
    CredentialReference = "mail-application",
    AllowedAgents = ["alice:mail-agent"],
    Resources = new() {
        ["graph"] = new() {
            BaseUrl = "https://graph.microsoft.com/v1.0/",
            Scopes = ["https://graph.microsoft.com/.default"]
        }
    }
};
await admin.SaveAsync("mail-service-principal", mail, "*");
```

The app registration must have the appropriate Microsoft Graph **application**
permissions and tenant administrator consent. For app-only mail access use
`users/{mailbox}/messages`, not `/me`. Provider-side mailbox restrictions continue
to apply. FabrCore grants access to the connection; it does not grant Graph
permissions. Configure only the permissions/mailboxes the application needs.

The default credential provider resolves one of these server configuration keys:

* `FabrCore:ConnectionCredentials:mail-application:ManagedIdentityClientId` for
  a user-assigned managed identity trusted by a federated credential on the app.
  This authenticates the app and is separate from the agent's Entra child identity.
* `FabrCore:ConnectionCredentials:mail-application:Secret`
* `FabrCore:ConnectionCredentials:mail-application:CertificatePath` and optional
  `CertificatePassword` for a signing certificate with its private key.

Supply these through the host's protected configuration/vault system. Do not put
them in agent arguments, blueprints, cloud configuration documents, or client
requests. Certificate assertions are short-lived. An application can replace
`IConnectionCredentialProvider` to obtain federated client assertions or use a
different vault/HSM. Automatic managed-identity/federation discovery is not built
into the default provider.

Client credentials acquire a new access token when necessary; they do not need a
refresh token. Disconnect clears local cached authorization, but an enabled
application profile can acquire another token. Disable the profile to stop use.

## User consent in an external client

An authorization-code profile declares `Authority`, `ClientId`, exact HTTPS
`RedirectUris`, `SignInScopes` including `openid`, and allowed resources. Request
`offline_access` with Microsoft when continued refresh is needed. For Google,
use `https://accounts.google.com`; the provider adapter requests offline access.
Google service-account/domain-wide delegation uses a different grant and is not
implemented by the standard OAuth `ClientCredentials` mode.
The app registration must allow the same callback and OAuth client configuration.
If the client is confidential, configure its credential reference on the host.

```csharp
// http authenticates the current user to FabrCore, not to Graph or Google.
var connections = new FabrCoreConnectionsClient(http);
var transaction = await connections.BeginAsync(
    new("work", "https://my-client.example/connections/callback"));
// Client navigates the browser to transaction.AuthorizationUrl.
// Remember transaction.State and connection name in the client's session.

// On the registered callback, verify returned state against that client session.
await connections.CompleteAsync(new(
    "work", returnedState, returnedCode, returnedProviderError));
```

FabrCore generates state, nonce, and PKCE verifier, stores them protected for ten
minutes, and exchanges the code. The callback is on the external client. Complete
must authenticate as the same FabrCore principal as begin. A transaction is
consumed before exchange and cannot be replayed. An uncertain exchange requires
new consent rather than replaying a code. FabrCore validates the ID token's
signature, issuer, audience, lifetime, and nonce before linking the account.
With the `microsoft` provider, a person's principal (`entra-{tid}-{oid}`) can
only link their own account: another one is refused with `access-denied`. Begin
sends `login_hint` from the caller's token, so the provider offers that account.

Authorization codes, assertions, tokens, and callback query strings must be
excluded from application HTTP body/query logging. Cookie clients need a
same-origin mutation request. Cross-origin client apps should use authenticated
bearer requests and the host's explicit CORS policy.

The connection APIs return status, never access or refresh tokens. Provider
interaction/consent failures return `interaction-required`. Refresh is serialized
by a principal-owned Orleans grain, including refresh-token rotation.

When the provider refuses an authorization code connection's refresh token, the
connection drops it and lists as `interaction-required` until the person connects
again. The first failure's `ConnectionException.Notice` says so, with
`FabrCore:Connections:ReconnectUrl` if it's set, and an agent's `Connections`
sends it to the person with `SendToUserAsync`. Turn on a relay, such as Microsoft
365 Copilot's proactive messages, for it to reach someone who isn't connected.

## Agent SDK usage and MCP

Inside a `FabrCoreAgentProxy` implementation:

```csharp
using var graph = await Connections.GetHttpClientAsync("mail", "graph", ct);
var messages = await graph.GetStringAsync(
    "users/" + Uri.EscapeDataString(mailbox) + "/messages?$top=10", ct);

// Only when a trusted SDK requires the raw token:
var token = await Connections.GetAccessTokenAsync("mail", "graph", ct);
await trustedSdk.CallAsync(token.AccessToken, ct);
```

The authenticated client acquires/renews a token for each request, restricts URLs
to the configured resource base, disables cookies and redirects, and fails if its
connection is replaced or disconnected. Tokens are excluded from JSON serialization
and `ToString`; trusted code must still avoid logging `AccessToken` itself.

For HTTP MCP, set `McpServerConfig.Connection` to the agent's alias and `Resource`
to its configured resource name. Do not supply a static Authorization header.
Existing unauthenticated/static-header MCP configurations keep their behavior.
After reauthorizing/replacing a connection, reconfigure the agent to establish a
new MCP session. Token renewal within the same authorization works per request.

## Connections in plugins and standalone tools

**Version check.** The `FabrCorePlugin` base class and automatic connection binding
require the updated SDK. For v2.2.4 use the [agent-local wrapper](#older-sdks-and-direct-registry-calls).
Check the SDK loaded by the host before deploying.
The host still needs `AddFabrCoreConnections` with `Enabled = true` and, for
Entra Agent ID, `EntraAgentIdEnabled = true`.

### Pick the connection

- **Named application profile.** For the [Graph plugin](skills/fabrcore-connections/assets/GraphMailPlugin.cs),
  take the `mail-service` example above and set the following fields **before**
  saving it under `mail-service-principal`. The host resolves the blueprint
  credential from the reference. Use an exact handle grant instead of the type
  grant if access should be limited to one instance.

```csharp
mail.Authentication = ConnectionAuthentication.AgentIdApplication;
mail.ClientId = blueprintClientId;
mail.CredentialReference = "mail-blueprint";
mail.AgentIdentityClientId = childClientId;
mail.AllowedAgents = [];
mail.AllowedAgentTypes = ["mail-reader"];
```

Use this agent configuration fragment. The plugin alias and connection alias
both happen to be `mail`. They are independent. The value of `connections` is
a JSON **string** in the agent's string dictionary.

```json
{
  "Handle": "alice:inbox",
  "AgentType": "mail-reader",
  "Plugins": ["mail"],
  "Args": {
    "mail:Mailbox": "user@test.com",
    "connections": "{\"mail\":{\"ownerPrincipal\":\"mail-service-principal\",\"name\":\"mail-service\"}}"
  }
}
```

- **Managed Entra identity.** For the [static Graph tool](skills/fabrcore-connections/assets/GraphMailTools.cs),
  link the registration or owner-scoped type through the identity manager,
  configure its `graph` resource, and set `"Tools": ["has-mail-since"]`.
  The tool calls `"$agent-identity"` directly. No `connections` entry is needed.
  If there is no match, the HTTP facade raises `identity-required` and tries
  to notify the user. Do not fall back to a different identity.

Either code sample can use either alias. Both expect `graph` with base URL
`https://graph.microsoft.com/v1.0/` and scope `https://graph.microsoft.com/.default`.
Grant the child the required application access and verify mailbox restrictions
in the target tenant. Microsoft lists `Mail.ReadBasic.All` as the least privileged
application permission for [listing folder messages](https://learn.microsoft.com/en-us/graph/api/mailfolder-list-messages?view=graph-rest-1.0).
Review [Agent ID authorization](https://learn.microsoft.com/en-us/entra/agent-id/authorization-agent-id)
before granting access. App-only calls use `users/{UPN}/...` with a relative path.

### Bind the tool

Include the sample's assembly in host discovery. Keep the agent's usual
`var tools = await ResolveConfiguredToolsAsync();` and pass the result to
`CreateChatClientAgent`. No callback or plugin lookup is required.

- **New plugins.** Derive from `FabrCorePlugin` in `FabrCore.Sdk`. Use
  `using var graph = await Connections.GetHttpClientAsync("mail", "graph", ct);`
  inside a tool. The sample validates `GetRequiredSetting("Mailbox")` once in
  `OnInitializeAsync()`. Omit the override if no setup is needed.
- **Static tools.** Declare an `IAgentConnections connections` parameter from
  `FabrCore.Connections`. FabrCore supplies it and excludes it from the model's
  schema. Only `since` is a model argument in `HasMailSince`.
- **Existing interface implementations.** Keep `IFabrCorePlugin`. On the updated
  SDK use the same method parameter or resolve
  `serviceProvider.GetRequiredService<IAgentConnections>()` in `InitializeAsync`.
  Read the mailbox with `config.GetPluginSetting("mail", "Mailbox")`.
- **Internal specialists.** `ResolveInternalAgentToolsAsync` binds the same
  owning agent identity for explicitly selected tools. Keep the usual risk checks.

Validate the mailbox UPN, escape the path segment and omit it from tool
parameters. `ConnectionResource` has only `BaseUrl` and `Scopes`. Keep control of
who can edit agent settings. A setting alone cannot enforce mailbox authorization.

Do not register a shared facade or assemble a caller in plugin code.
`IConnectionService` is a trusted host service. It checks profile grants but
trusts the caller supplied by its invoker. Calling it directly loses the facade's
diagnostic guard, binding selection and user notifications. `GetAgentHandle()`
only returns the suffix, and the string overloads omit the type required for
type grants. The proxy supplies all three caller fields for both tool styles.

### Client lifetime and failures

Acquire and dispose one client per tool call. Reuse it for requests within that
call. The handler checks the session and asks the broker for a token on every send.
The broker reuses valid tokens and renews them as needed.

- On `connection-changed`, discard the stale client. After replacement or
  reauthorization a fresh call with the same binding picks up the current session
  without agent reconfiguration. Do not silently replay writes. Reconfigure when
  agent arguments change or an existing MCP session needs rebuilding.
- `feature-disabled` can occur on use even if the facade resolved. Check host
  registration, feature flags and the profile. For `access-denied` check the
  full handle, type, owner, registration and resource. A Graph HTTP 403 calls
  for checking downstream permissions and mailbox policy.
- A delegated connection may require interactive sign-in again. An enabled
  app-only connection can reacquire tokens after disconnect. Disable its profile
  to prevent further use. Never log or return tokens or raw error bodies.

### Older SDKs and direct registry calls

The public registry methods do not create a bound facade, even with an agent
host. Plain `AIFunctionFactory.Create` also lacks FabrCore parameter binding.
On an older proxy, wrap the static sample in a local function that captures
`Connections`. Omit `has-mail-since` from `Tools` to avoid duplicate registration.

```csharp
// In OnInitialize, before CreateChatClientAgent. Import Microsoft.Extensions.AI.
var tools = await ResolveConfiguredToolsAsync();
Task<bool> HasMailSince(DateTimeOffset since, CancellationToken ct) =>
    GraphMailTools.HasMailSince(since, Connections, ct);
tools.Add(AIFunctionFactory.Create(HasMailSince, "HasMailSince",
    "Check whether the approved inbox received mail since a given time."));
```

Use only `GraphMailTools.cs` for this fallback. The plugin sample requires
`FabrCorePlugin`. If the mailbox must come from settings on v2.2.4, read and
validate `config.GetPluginSetting("mail", "Mailbox")` in the agent and capture
the value in the local function. Keep it out of the function parameters.
An agent-local function does not go through registry plugin initialization,
disposal or the registry's verifiable execution wrapper.

## Reusable blueprints

`connectedAgents` is a top-level canonical blueprint extension. Defaults apply
to every agent in that group. An agent can override individual bindings through
its `args.connections` JSON string. `$principal` resolves at deployment time.
Expansion and preview compute configurations only: no provisioning, grants,
consent, token acquisition, or remote requests happen during preview.

```json
{
  "name": "work-assistant",
  "connectedAgents": {
    "connections": {
      "work": { "ownerPrincipal": "$principal", "name": "workiq" }
    },
    "agents": [{
      "handle": "copilot",
      "agentType": "remote-agent",
      "args": {
        "provider": "work-iq",
        "connection": "work",
        "resource": "workiq",
        "endpoint": "https://workiq.svc.cloud.microsoft/a2a/",
        "timeZone": "America/Chicago"
      }
    }]
  }
}
```

Provision the `workiq` profile separately and allow the deployed full handle,
for example `alice:copilot`. For a service connection use its explicit owner
instead of `$principal`. Agent ID bindings live on the referenced connection
profile; blueprints reuse them without carrying credentials or provisioning
Microsoft directory objects.

## Copilot Studio and Work IQ

Remote agents run behind ordinary FabrCore handles. A user and that user's agents
share the remote handle's conversation. Cross-principal callers are rejected.
Context is stored in normal FabrCore agent state and survives failover when the
host has durable storage. Changing endpoint, provider, connection binding, or
authorization resets that context.

* `provider = work-iq` uses A2A 1.0, streaming by default. Set `streaming = false`
  for synchronous send. Configure the delegated Work IQ resource scope
  `api://workiq.svc.cloud.microsoft/WorkIQAgent.Ask`. Work IQ uses delegated
  permissions; an app-only Graph registration is not a substitute.
* `provider = copilot-studio` uses `Microsoft.Agents.CopilotStudio.Client`
  `1.3.171-beta`. Set `endpoint` to the published agent's direct-connect URL and
  resource base URL to its HTTPS origin/path. Configure delegated
  `https://api.powerplatform.com/CopilotStudio.Copilots.Invoke` consent.
  FabrCore does not treat inbound Studio A2A support as proof of outbound Studio
  A2A support. This adapter uses the Studio client SDK.
* Work IQ tools can also use authenticated MCP or ordinary plugin HTTP calls.
  No dedicated Work IQ tool runtime is required. Configure the resource scopes
  from the current Work IQ permission reference for the chosen endpoint.

Work IQ replies retain structured artifacts in `AgentMessage.Data`. Streaming
progress is delivered as `_remote-progress` messages; Studio typing uses `_status`.
Work IQ task/context IDs persist as updates arrive. Send message types
`_remote-task-status`, `_remote-task-resume`, or `_remote-task-cancel` to inspect,
subscribe to, or cancel the current task. `_remote-reset` starts a fresh local
conversation binding; it does not cancel provider execution. Nonterminal tasks
return `_remote-task` and task metadata. Timeouts are not automatically retried;
inspect a known task before deciding whether to send again. No task ID can be
recovered when a provider request was accepted but no response arrived.

## Optional Entra Agent ID

Ordinary application registrations and user OAuth do not need Entra Agent ID.
When separately enabled, configure:

* `Authentication = AgentIdApplication` or `AgentIdOnBehalfOf`;
* `ClientId` and `CredentialReference` for the agent identity blueprint;
* `AgentIdentityClientId` for the provisioned child agent identity;
* `BlueprintAudience` for the blueprint API in the delegated case.

The implementation obtains the parent's exchange token with `fmi_path` set to the
child, then uses that token as the child's client assertion. Delegated mode also
requires a validated human assertion targeting the blueprint API. The client
obtains that assertion interactively, then submits it using
`ConnectAssertionAsync(new(connectionName, userAssertion))`. Conventional
`OnBehalfOf` uses the ordinary app's credential and incoming API audience instead.
OBO refresh uses a resource refresh token if the provider issues one; otherwise
the client must provide a current assertion. There is no fallback to app-only
permissions after a delegated denial.

This is a protocol implementation behind FabrCore's SDK facade, not automatic
Entra directory provisioning. Blueprint/identity creation, consent, sponsors,
tenant governance, and directory lifecycle remain external administrative steps.
The credential-provider extension supports integrating additional Microsoft
identity tooling. Agent ID compatibility with each target Microsoft API must be
validated in the target tenant; it is not implied by supporting the exchange.

## Cloud administration and encrypted handoffs

Capability discovery advertises `connections`, `connectedAgents`, and the
separately enabled `entra-agent-id` / `encrypted-client-handoff` features, and a
`remote-agents` service with the `work-iq` and `copilot-studio` providers.
Administration uses the existing privileged outbound cloud command channel:

| Method | Path under `/fabrcoreapi/admin/v1/principals/{principal}/connections` |
| --- | --- |
| GET | `/` — statuses |
| GET | `/{name}` — profile and revision |
| PUT | `/{name}` — profile; required `If-Match` revision (`*` for create) |
| DELETE | `/{name}/authorization` — clear cached authorization |
| POST | `/{name}/handoff` — short-lived public key challenge |
| POST | `/{name}/handoff/complete` — encrypted user operation |

User endpoints under `/fabrcoreapi/connections/v1` provide GET status, POST
`begin`, `complete`, `assertion`, and DELETE `/{name}`. They use authenticated user
identity and do not accept an owner override. They are not the cloud admin routes.

For clients that reach the cluster through a cloud broker, enable
`ClientHandoffEnabled` and configure `HandoffAuthority` / `HandoffAudience` for a
delegated access token intended for the FabrCore API. The default validator uses
Entra user claims. Other authentication systems implement
`IConnectionHandoffPrincipalValidator`; it must validate a signed token and map
the trusted subject to a FabrCore principal. Never trust an owner string from
the broker as proof that the user consented.

```csharp
// The app obtains this challenge through its authorized cloud backend.
var challenge = await admin.CreateHandoffAsync(owner, "work");

// Encrypt in the client BEFORE sending the result to the cloud backend.
var envelope = ConnectionHandoff.Encrypt(challenge, new() {
    UserProof = fabrcoreAudienceUserToken,
    Operation = "complete",
    State = returnedState,
    AuthorizationCode = returnedCode
});
// Only envelope crosses the durable cloud command channel.
await admin.CompleteHandoffAsync(owner, "work", envelope);
```

Use a fresh challenge for each operation (`begin`, `complete`, `assertion`, or
`disconnect`). Challenges expire in five minutes and are consumed durably before
decryption/validation. AES-256-GCM encrypts the payload; RSA-OAEP-SHA256 wraps its
key. Private keys and grants are encrypted in cluster storage. TLS and a trusted
cloud broker are still required to deliver the authentic cluster public key.
Neither administrator identity nor possession of an envelope replaces user proof.

Insights exposes these admin paths through its existing scoped cluster proxy and
connect broker. Its environment Connections page manages metadata, grants, and
disconnects. The client consent UI belongs to the external application. Any other
cloud server can implement the same transport. The reference cloud server can
forward these endpoints unchanged; it is a single-process conformance fixture,
not a durable production broker. Never send plaintext assertions or codes through
its ordinary command API.

## Validation and current boundaries

Automated coverage includes disabled registration, principal isolation, explicit
application grants, bounded HTTP destinations, token redaction, protected Orleans
persistence, conditional profile updates, stale client rejection, handoff owner
proof/replay/tampering, OAuth wire exchanges, and Work IQ stream/task parsing.
No real Microsoft/Google tenant credentials were used for validation. Deployment
requires tenant consent and live smoke tests for login, renewal, Studio, Work IQ,
and any selected Agent ID combination. Provider-side revocation and consent remain
provider operations; disconnect here clears FabrCore's local authorization.

References: [Work IQ A2A](https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/a2a/overview),
[Work IQ API](https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/api-overview),
[Entra Agent ID](https://learn.microsoft.com/en-us/entra/agent-id/),
[Microsoft Agents SDK](https://github.com/microsoft/Agents),
[OAuth client credentials](https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-client-creds-grant-flow).
