using FabrCore.Core;
using FabrCore.Core.Acl;
using FabrCore.Core.Auditing;
using FabrCore.Core.Monitoring;
using FabrCore.Core.VerifiableExecution;
using FabrCore.Host.A2A;
using FabrCore.Host.Configuration;
using FabrCore.Host.Services;
using FabrCore.Host.Security;
using FabrCore.Sdk;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyModel;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Orleans.Hosting;
using OpenTelemetry.Trace;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;

namespace FabrCore.Host
{

    public class FabrCoreServerOptions
    {
        internal List<Configuration.Cloud.RuntimeConfigurationRule> RuntimeRules { get; } = [];

        /// <summary>Registers a pure, named rule evaluated after cloud inputs and before consumers, and on refresh/preview.</summary>
        public FabrCoreServerOptions ConfigureRuntime(string name, Action<Configuration.Cloud.RuntimeConfigurationContext> configure)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(configure);
            RuntimeRules.Add(new(name, configure));
            return this;
        }
        /// <summary>
        /// Gets or sets optional assemblies which FabrCore should load in addition to the
        /// application assembly. The application assembly and referenced FabrCore project/package
        /// dependencies are loaded automatically. Use this only for assemblies which are absent
        /// from the application's dependency graph, such as dynamically selected packages.
        /// </summary>
        public List<Assembly> AdditionalAssemblies { get; set; } = new();

        /// <summary>
        /// Gets or sets the exact assemblies scanned for agent, plugin, and standalone-tool
        /// aliases. This is independent from <see cref="AdditionalAssemblies"/>. When null,
        /// FabrCore scans all assemblies loaded in the current process, including the application
        /// assembly, its referenced FabrCore dependencies, and any <see cref="AdditionalAssemblies"/>
        /// loaded during server registration.
        /// </summary>
        public List<Assembly>? RegistryAssemblies { get; set; }

        internal TimeProviderRegistration TimeProviderRegistrationOptions { get; private set; } = TimeProviderRegistration.None;

        /// <summary>
        /// The implementation type for <see cref="IAgentManagementProvider"/>.
        /// Defaults to <see cref="OrleansAgentManagementProvider"/> which delegates to
        /// the <c>AgentManagementGrain</c> Orleans grain.
        /// </summary>
        internal Type AgentManagementProviderType { get; private set; } = typeof(OrleansAgentManagementProvider);

        /// <summary>
        /// The implementation type for <see cref="IAclEvaluator"/>.
        /// Defaults to <see cref="AclEvaluator"/>, the synchronous snapshot-backed evaluator.
        /// </summary>
        internal Type AclEvaluatorType { get; private set; } = typeof(AclEvaluator);

        /// <summary>
        /// The implementation type for <see cref="IAuditProvider"/>.
        /// Defaults to <see cref="InMemoryAuditProvider"/> so ACL denials and boundary crossings
        /// are visible out of the box. Call <see cref="UseNullAuditProvider"/> to disable.
        /// </summary>
        internal Type AuditProviderType { get; private set; } = typeof(InMemoryAuditProvider);

        /// <summary>
        /// The implementation type for <see cref="IAgentMessageMonitor"/>.
        /// Null by default (monitoring disabled). Call <see cref="UseAgentMessageMonitor{T}"/>
        /// or <see cref="UseInMemoryAgentMessageMonitor"/> to enable.
        /// </summary>
        internal Type? AgentMessageMonitorType { get; private set; }

        internal Type VerifiableExecutionStoreType { get; private set; } = typeof(InMemoryVerifiableExecutionStore);
        internal Type VerifiableExecutionSignerType { get; private set; } = typeof(NullVerifiableExecutionSigner);
        internal VerifiableExecutionOptions VerifiableExecutionOptions { get; } = new();

        /// <summary>
        /// Code-level override for the Agent2Agent (A2A) endpoints, applied after the <c>A2A</c>
        /// configuration section is bound. Null leaves A2A entirely configuration-driven.
        /// </summary>
        internal Action<A2AOptions>? A2AConfigure { get; private set; }

        /// <summary>
        /// Explicitly registered <see cref="IFabrCoreConfigurationStore"/> implementation type.
        /// Null selects by configuration: the cloud server store when
        /// <c>FabrCore:CloudServer:Enabled</c> is true, otherwise the local fabrcore.json store.
        /// </summary>
        internal Type? ConfigurationStoreType { get; private set; }

        /// <summary>
        /// Explicitly registered Orleans provider. When null, <see cref="FabrCoreHostExtensions.AddFabrCoreServer"/>
        /// auto-discovers a provider matching <see cref="OrleansClusterOptions.ClusteringMode"/> by convention.
        /// </summary>
        internal IFabrCoreOrleansProvider? OrleansProvider { get; private set; }

        /// <summary>
        /// Gets or sets an Orleans silo configuration callback which runs after FabrCore's
        /// selected clustering provider and before FabrCore grain registration. Use this to
        /// configure transport TLS and other provider-independent Orleans features without
        /// calling <c>UseOrleans</c> a second time.
        /// </summary>
        public Action<ISiloBuilder>? PostConfigureOrleans { get; set; }

        /// <summary>
        /// Options controlling LLM call capture behavior. Registered as a singleton and consumed
        /// by <see cref="InMemoryAgentMessageMonitor"/> and <c>TokenTrackingChatClient</c>.
        /// </summary>
        internal LlmCaptureOptions LlmCaptureOptions { get; } = new LlmCaptureOptions();

        /// <summary>
        /// Configures a custom <see cref="IAgentManagementProvider"/> implementation for
        /// agent/client registration, tracking, and lifecycle management.
        /// </summary>
        /// <typeparam name="T">The provider implementation type.</typeparam>
        public FabrCoreServerOptions UseAgentManagementProvider<T>() where T : class, IAgentManagementProvider
        {
            AgentManagementProviderType = typeof(T);
            return this;
        }

        /// <summary>
        /// Configures a custom <see cref="IAclEvaluator"/> implementation for access control
        /// decisions. The default is <see cref="AclEvaluator"/>. Custom evaluators must honor
        /// the synchronous no-I/O contract — they run inside grain turns on the message hot path.
        /// </summary>
        /// <typeparam name="T">The evaluator implementation type.</typeparam>
        public FabrCoreServerOptions UseAclEvaluator<T>() where T : class, IAclEvaluator
        {
            AclEvaluatorType = typeof(T);
            return this;
        }

        /// <summary>
        /// Configures a custom <see cref="IAuditProvider"/> implementation for security audit
        /// events (database, SIEM, event hub, etc.). The default is <see cref="InMemoryAuditProvider"/>.
        /// </summary>
        /// <typeparam name="T">The provider implementation type.</typeparam>
        public FabrCoreServerOptions UseAuditProvider<T>() where T : class, IAuditProvider
        {
            AuditProviderType = typeof(T);
            return this;
        }

        /// <summary>
        /// Configures a custom <see cref="IFabrCoreConfigurationStore"/> implementation as the
        /// source of model/API-key configuration, overriding both the local fabrcore.json store
        /// and the built-in Cloud Server feature.
        /// </summary>
        /// <typeparam name="T">The store implementation type.</typeparam>
        public FabrCoreServerOptions UseConfigurationStore<T>() where T : class, IFabrCoreConfigurationStore
        {
            ConfigurationStoreType = typeof(T);
            return this;
        }

        /// <summary>
        /// Uses the built-in <see cref="InMemoryAuditProvider"/> (the default): a bounded FIFO
        /// buffer sized by <c>FabrCore:Audit:MaxBufferedEvents</c>.
        /// </summary>
        public FabrCoreServerOptions UseInMemoryAuditProvider()
        {
            AuditProviderType = typeof(InMemoryAuditProvider);
            return this;
        }

        /// <summary>
        /// Disables security audit recording entirely.
        /// </summary>
        public FabrCoreServerOptions UseNullAuditProvider()
        {
            AuditProviderType = typeof(NullAuditProvider);
            return this;
        }

        /// <summary>
        /// Configures the <see cref="TimeProvider"/> used by Orleans for silo scheduling,
        /// timers, and reminders.
        /// </summary>
        /// <param name="provider">The time provider instance to register as a singleton.</param>
        public FabrCoreServerOptions UseTimeProvider(TimeProvider provider)
        {
            ArgumentNullException.ThrowIfNull(provider);

            TimeProviderRegistrationOptions = TimeProviderRegistration.ForInstance(provider);
            return this;
        }

        /// <summary>
        /// Configures the <see cref="TimeProvider"/> implementation used by Orleans for
        /// silo scheduling, timers, and reminders.
        /// </summary>
        /// <typeparam name="TTimeProvider">The singleton time provider implementation type.</typeparam>
        public FabrCoreServerOptions UseTimeProvider<TTimeProvider>() where TTimeProvider : TimeProvider
        {
            TimeProviderRegistrationOptions = TimeProviderRegistration.ForType(typeof(TTimeProvider));
            return this;
        }

        /// <summary>
        /// Configures a custom <see cref="IAgentMessageMonitor"/> implementation for
        /// agent message monitoring.
        /// </summary>
        /// <typeparam name="T">The monitor implementation type.</typeparam>
        public FabrCoreServerOptions UseAgentMessageMonitor<T>() where T : class, IAgentMessageMonitor
        {
            AgentMessageMonitorType = typeof(T);
            return this;
        }

        /// <summary>
        /// Enables agent message monitoring with the built-in <see cref="InMemoryAgentMessageMonitor"/>.
        /// Messages are stored in a bounded FIFO buffer (default 5000) with accumulated token tracking.
        /// </summary>
        /// <param name="configureLlmCapture">
        /// Optional callback to configure LLM call capture. By default only metadata
        /// (model, tokens, duration, finish reason) is captured. Set
        /// <see cref="LlmCaptureOptions.CapturePayloads"/> to true to also capture prompts and
        /// responses — be sure to configure <see cref="LlmCaptureOptions.Redact"/> when doing so,
        /// as prompts may contain PII or secrets.
        /// </param>
        public FabrCoreServerOptions UseInMemoryAgentMessageMonitor(Action<LlmCaptureOptions>? configureLlmCapture = null)
        {
            AgentMessageMonitorType = typeof(InMemoryAgentMessageMonitor);
            configureLlmCapture?.Invoke(LlmCaptureOptions);
            return this;
        }

        /// <summary>
        /// Registers an Orleans clustering/persistence/reminders/streaming provider for
        /// <see cref="FabrCoreHostExtensions.AddFabrCoreServer"/>. Provider packages expose
        /// shorthand extensions (e.g. <c>UseSqlServer()</c> from FabrCore.Host.SqlServer,
        /// <c>UseAzureStorage()</c> from FabrCore.Host.AzureStorage). Explicit registration is
        /// optional — referencing a provider package and setting <c>FabrCore:Orleans:ClusteringMode</c>
        /// is enough for convention-based discovery.
        /// </summary>
        public FabrCoreServerOptions UseOrleansProvider(IFabrCoreOrleansProvider provider)
        {
            ArgumentNullException.ThrowIfNull(provider);
            OrleansProvider = provider;
            return this;
        }

        /// <summary>Sets <see cref="PostConfigureOrleans"/>.</summary>
        public FabrCoreServerOptions ConfigureOrleans(Action<ISiloBuilder> configure)
        {
            ArgumentNullException.ThrowIfNull(configure);
            PostConfigureOrleans = configure;
            return this;
        }

        public FabrCoreServerOptions UseVerifiableExecution(Action<VerifiableExecutionOptions>? configure = null)
        {
            VerifiableExecutionOptions.Enabled = true;
            configure?.Invoke(VerifiableExecutionOptions);
            return this;
        }

        /// <summary>
        /// Configures the Agent2Agent (A2A) endpoints in code, on top of the <c>A2A</c>
        /// configuration section. Every FabrCore server has A2A available; it stays inert until
        /// <c>A2A:Enabled</c> is true or this callback sets <see cref="A2AOptions.Enabled"/>.
        /// </summary>
        /// <example>
        /// <code>
        /// builder.AddFabrCoreServer(new FabrCoreServerOptions()
        ///     .ConfigureA2A(a2a =>
        ///     {
        ///         a2a.Enabled = true;
        ///         a2a.Discovery.AgentTypes = A2ADiscoveryMode.Described;
        ///     }));
        /// </code>
        /// </example>
        public FabrCoreServerOptions ConfigureA2A(Action<A2AOptions> configure)
        {
            ArgumentNullException.ThrowIfNull(configure);
            A2AConfigure = A2AConfigure is null
                ? configure
                : options => { A2AConfigure(options); configure(options); };
            return this;
        }

        public FabrCoreServerOptions UseVerifiableExecutionStore<T>() where T : class, IVerifiableExecutionStore
        {
            VerifiableExecutionStoreType = typeof(T);
            return this;
        }

        public FabrCoreServerOptions UseVerifiableExecutionSigner<T>() where T : class, IVerifiableExecutionSigner
        {
            VerifiableExecutionSignerType = typeof(T);
            return this;
        }

        public FabrCoreServerOptions UseLocalCertificateVerifiableExecutionSigner()
        {
            VerifiableExecutionSignerType = typeof(LocalCertificateVerifiableExecutionSigner);
            return this;
        }

        internal sealed class TimeProviderRegistration
        {
            public static TimeProviderRegistration None { get; } = new(null, null);

            private TimeProviderRegistration(TimeProvider? instance, Type? implementationType)
            {
                Instance = instance;
                ImplementationType = implementationType;
            }

            public TimeProvider? Instance { get; }
            public Type? ImplementationType { get; }
            public bool IsConfigured => Instance is not null || ImplementationType is not null;

            public static TimeProviderRegistration ForInstance(TimeProvider instance)
                => new(instance, null);

            public static TimeProviderRegistration ForType(Type implementationType)
                => new(null, implementationType);
        }
    }

    /// <summary>
    /// Obsolete alias for FabrCoreServerOptions. Use FabrCoreServerOptions instead.
    /// </summary>
    [Obsolete("Use FabrCoreServerOptions instead.")]
    public class StandaloneServerOptions : FabrCoreServerOptions { }

    public static class FabrCoreHostExtensions
    {
        private static readonly ActivitySource ActivitySource = new("FabrCore.Host.Extensions");
        private static readonly Meter Meter = new("FabrCore.Host.Extensions");
        private static int _fabrCoreListenerRegistered;

        /// <summary>
        /// Registers a process-wide <see cref="ActivityListener"/> for all FabrCore.* ActivitySources
        /// so that <c>ActivitySource.StartActivity</c> calls actually materialize <see cref="Activity"/>
        /// instances (and therefore populate <c>Activity.Current.TraceId</c> / <c>SpanId</c>). Without this,
        /// ingress-point trace stamping is a no-op. Consumers can still add their own OpenTelemetry
        /// TracerProvider with exporters on top — multiple listeners coexist safely.
        /// </summary>
        private static void EnsureFabrCoreActivityListenerRegistered()
        {
            if (Interlocked.Exchange(ref _fabrCoreListenerRegistered, 1) == 1) return;

            ActivitySource.AddActivityListener(new ActivityListener
            {
                ShouldListenTo = source => source.Name.StartsWith("FabrCore.", StringComparison.Ordinal),
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            });
        }

        // Metrics
        private static readonly Counter<long> ServerConfiguredCounter = Meter.CreateCounter<long>(
            "fabrcore.host.server.configured",
            description: "Number of standalone servers configured");

        private static readonly Counter<long> ErrorCounter = Meter.CreateCounter<long>(
            "fabrcore.host.errors",
            description: "Number of errors encountered in host extensions");

        public static WebApplication UseFabrCoreServer(this WebApplication app, FabrCoreServerOptions? options = null)
        {
            using var activity = ActivitySource.StartActivity("UseFabrCoreServer", ActivityKind.Internal);
            var logger = app.Services.GetRequiredService<ILogger<WebApplication>>();

            activity?.SetTag("options.has_additional_assemblies", options?.AdditionalAssemblies?.Count > 0);
            activity?.SetTag("options.assembly_count", options?.AdditionalAssemblies?.Count ?? 0);

            logger.LogInformation("Configuring FabrCore server");
            logger.LogDebug("Additional assemblies count: {AssemblyCount}", options?.AdditionalAssemblies?.Count ?? 0);

            try
            {
                // Map FabrCore API controllers
                app.UseAuthentication();
                app.UseAuthorization();
                app.MapControllers();
                logger.LogInformation("FabrCore API controllers mapped");

                // Map health endpoints for Kubernetes-style probes.
                // /health/live: process is alive (no tagged checks required).
                // /health/ready: Orleans cluster client is ready (tagged "ready").
                // /health: detailed JSON served by HealthController (registered above).
                app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
                {
                    Predicate = _ => false // no checks run — just a liveness ping
                });
                app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
                {
                    Predicate = check => check.Tags.Contains("ready")
                });
                logger.LogInformation("Health endpoints mapped (/health, /health/live, /health/ready)");

                // Enable WebSocket support with configured keep-alive interval.
                var hostOptions = app.Services
                    .GetRequiredService<Microsoft.Extensions.Options.IOptions<Configuration.FabrCoreHostOptions>>()
                    .Value;
                app.UseWebSockets(new WebSocketOptions
                {
                    KeepAliveInterval = hostOptions.WebSocketKeepAliveInterval,
                });
                logger.LogInformation(
                    "WebSocket support enabled (keep-alive {KeepAlive}, path {Path})",
                    hostOptions.WebSocketKeepAliveInterval, hostOptions.WebSocketPath);

                // Add WebSocket middleware (path resolved from FabrCoreHostOptions).
                app.UseMiddleware<FabrCore.Host.WebSocket.WebSocketMiddleware>();
                logger.LogInformation("WebSocket middleware added");

                // Agent2Agent (A2A) endpoints. No-ops unless A2A:Enabled is true.
                app.UseA2A();

                logger.LogInformation("FabrCore server configured successfully");
                activity?.SetStatus(ActivityStatusCode.Ok);
                return app;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error configuring FabrCore server");
                activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                activity?.AddException(ex);
                ErrorCounter.Add(1, new KeyValuePair<string, object?>("error.type", "server_configuration_failed"));
                throw;
            }
        }

        /// <summary>
        /// Obsolete alias for UseFabrCoreServer. Use UseFabrCoreServer instead.
        /// </summary>
        [Obsolete("Use UseFabrCoreServer instead.")]
        public static WebApplication UseFabrCoreStandaloneServer(this WebApplication app, FabrCoreServerOptions? options = null)
            => UseFabrCoreServer(app, options);

        /// <summary>
        /// Registers FabrCore's non-Orleans services (DI, controllers, background services).
        /// <para>
        /// Use this when you are calling <c>builder.UseOrleans()</c> yourself and using
        /// <see cref="FabrCoreSiloBuilderExtensions.AddFabrCore"/> for the Orleans-specific parts.
        /// </para>
        /// </summary>
        public static WebApplicationBuilder AddFabrCoreServices(this WebApplicationBuilder builder, FabrCoreServerOptions? options = null)
        {
            EnsureFabrCoreActivityListenerRegistered();

            using var activity = ActivitySource.StartActivity("AddFabrCoreServices", ActivityKind.Internal);
            options ??= new FabrCoreServerOptions();

            // Create a temporary logger factory to log during setup
            using var loggerFactory = LoggerFactory.Create(loggingBuilder =>
            {
                loggingBuilder.AddConsole();
            });
            var logger = loggerFactory.CreateLogger("FabrCore.Host.Extensions");

            logger.LogInformation("Adding FabrCore services - Environment: {Environment}", builder.Environment.EnvironmentName);

            try
            {
                // Cloud-delivered settings are layered into IConfiguration first, because the
                // values that make remote provisioning worthwhile (Orleans clustering, connection
                // strings) are read while the silo is built and never again. A no-op unless the
                // Cloud Server feature and its Settings sub-feature are both enabled.
                A2AExtensions.AddLegacyConfigurationFallback(builder);
                // The host's own database goes on top first, so what a cloud server sends for it is ignored.
                Database.FabrCoreHostDatabase.Apply(builder.Configuration, builder.Configuration);
                var cloudSettings = Configuration.Cloud.CloudSettingsBootstrapper.TryApply(builder, loggerFactory);
                if (cloudSettings is not null)
                {
                    builder.Services.AddSingleton(cloudSettings);
                }

                builder.Services.TryAddSingleton<Configuration.Cloud.FabrCoreSettingsCatalog>();
                var runtimeState = new Configuration.Cloud.RuntimeConfigurationState(builder.Configuration,
                    builder.Environment.EnvironmentName, options.RuntimeRules, cloudSettings);
                builder.Services.AddSingleton(runtimeState);
                builder.Services.AddHostedService<Configuration.Cloud.RuntimeConfigurationLifecycle>();
                Configuration.Cloud.RuntimeOptionsObservation.AddSnapshot<FabrCoreHostOptions>(builder.Services, FabrCoreHostOptions.SectionName);
                Configuration.Cloud.RuntimeOptionsObservation.AddSnapshot<FabrCoreWebSocketOptions>(builder.Services, FabrCoreWebSocketOptions.SectionName);
                Configuration.Cloud.RuntimeOptionsObservation.AddSnapshot<FabrCoreAclOptions>(builder.Services, FabrCoreAclOptions.SectionName);
                Configuration.Cloud.RuntimeOptionsObservation.AddSnapshot<FabrCore.Core.Auditing.AuditOptions>(builder.Services, "FabrCore:Audit");
                Configuration.Cloud.RuntimeOptionsObservation.AddSnapshot<AgentGrainOptions>(builder.Services, AgentGrainOptions.SectionName);
                Configuration.Cloud.RuntimeOptionsObservation.AddSnapshot<PrincipalGrainOptions>(builder.Services, PrincipalGrainOptions.SectionName);
                Configuration.Cloud.RuntimeOptionsObservation.AddSnapshot<PrincipalContextOptions>(builder.Services, PrincipalContextOptions.SectionName);
                Configuration.Cloud.RuntimeOptionsObservation.AddSnapshot<PrincipalDeliveryOptions>(builder.Services, PrincipalDeliveryOptions.SectionName);
                Configuration.Cloud.RuntimeOptionsObservation.AddMonitor<GatewayDiscoveryOptions>(builder.Services, GatewayDiscoveryOptions.SectionName);

                var applicationAssemblies = LoadApplicationAssemblies(
                    builder.Environment.ApplicationName,
                    options.AdditionalAssemblies);
                activity?.SetTag("application_assemblies.count", applicationAssemblies.Count);
                logger.LogDebug(
                    "Application assembly and {AdditionalAssemblyCount} additional assemblies loaded before discovery",
                    Math.Max(0, applicationAssemblies.Count - 1));

                builder.Services.AddHttpContextAccessor();
                logger.LogDebug("HttpContextAccessor added");

                builder.Services
                    .AddAuthentication()
                    .AddScheme<Configuration.FabrCoreAdminAuthenticationOptions, Security.FabrCoreAdminAuthenticationHandler>(
                        Security.FabrCoreAdminAuthenticationDefaults.Scheme,
                        schemeOptions =>
                        {
                            builder.Configuration
                                .GetSection(Configuration.FabrCoreAdminAuthenticationOptions.SectionName)
                                .Bind(schemeOptions);
                        });
                builder.Services.AddAuthorization(authorization =>
                {
                    authorization.AddPolicy(
                        Security.FabrCoreAdminAuthenticationDefaults.Policy,
                        policy => policy
                            .AddAuthenticationSchemes(Security.FabrCoreAdminAuthenticationDefaults.Scheme)
                            .RequireAuthenticatedUser());
                });
                logger.LogDebug("FabrCore administration authentication registered");

                ConfigureTimeProvider(builder.Services, options.TimeProviderRegistrationOptions);
                logger.LogDebug("TimeProvider configured for Orleans");

                builder.Services.AddControllers()
                    .AddApplicationPart(typeof(FabrCoreServerOptions).Assembly);
                logger.LogDebug("FabrCore API controllers registered");

                builder.Services.AddSingleton<FabrCore.Sdk.IFabrCoreChatClientService, FabrCore.Sdk.FabrCoreChatClientService>();
                logger.LogDebug("FabrCoreChatClientService added");
                builder.Services.TryAddSingleton<Services.IFabrCoreBlueprintService, Services.FabrCoreBlueprintService>();
                logger.LogDebug("FabrCore blueprint service added");

                // Model/API-key configuration store: local fabrcore.json by default, a remote
                // cloud server when FabrCore:CloudServer:Enabled is set (see the Cloud Server
                // feature in docs/cloud-server-protocol.md), or an explicit custom store via
                // FabrCoreServerOptions.UseConfigurationStore<T>().
                if (options.ConfigurationStoreType is not null)
                {
                    builder.Services.TryAddSingleton(typeof(IFabrCoreConfigurationStore), options.ConfigurationStoreType);
                    logger.LogInformation("FabrCore configuration store: {StoreType}", options.ConfigurationStoreType.Name);
                }
                else if (builder.Configuration.GetValue<bool>($"{Configuration.CloudServerOptions.SectionName}:Enabled"))
                {
                    builder.Services.AddHttpClient(Services.CloudServer.CloudServerApiClient.HttpClientName);
                    builder.Services.AddHttpClient(Services.CloudServer.CloudServerSyncService.LocalAdminHttpClientName);
                    builder.Services.AddSingleton<Services.CloudServer.CloudServerConnectClient>();
                    builder.Services.AddSingleton<Services.CloudServer.CloudServerApiClient>();
                    builder.Services.AddSingleton<Services.CloudServer.CloudConfigurationDiskCache>();
                    builder.Services.AddSingleton<Services.CloudServer.CloudServerConfigurationStore>();
                    builder.Services.TryAddSingleton<IFabrCoreConfigurationStore>(sp =>
                        sp.GetRequiredService<Services.CloudServer.CloudServerConfigurationStore>());
                    builder.Services.AddHostedService<Services.CloudServer.CloudServerSyncService>();
                    logger.LogInformation(
                        "FabrCore configuration store: Cloud Server ({Url})",
                        builder.Configuration[$"{Configuration.CloudServerOptions.SectionName}:Url"]
                            ?? Configuration.CloudServerOptions.DefaultUrl);
                }
                else
                {
                    builder.Services.TryAddSingleton<IFabrCoreConfigurationStore, LocalFileConfigurationStore>();
                    logger.LogDebug("FabrCore configuration store: local fabrcore.json");
                }

                builder.Services.TryAddSingleton<
                    FabrCore.Sdk.IFabrCoreModelConfigurationResolver,
                    Services.ConfigurationStoreModelConfigurationResolver>();
                logger.LogDebug("In-process model configuration resolver added");
                // After the cloud sync service, so it sees the configuration the host starts with.
                builder.Services.AddHostedService(sp => ActivatorUtilities.CreateInstance<Services.ModelSignInStartupCheck>(sp));

                var registryAssemblies = options.RegistryAssemblies?.Distinct().ToArray();
                if (registryAssemblies is null)
                {
                    // Explicit factories are required here. Both registry implementations also
                    // expose an IEnumerable<Assembly> constructor for exact scopes, and the default
                    // DI activator would otherwise select it with an empty enumerable.
                    builder.Services.AddSingleton(serviceProvider =>
                        new FabrCore.Sdk.FabrCoreToolRegistry(
                            serviceProvider.GetRequiredService<ILogger<FabrCore.Sdk.FabrCoreToolRegistry>>()) { Features = serviceProvider.GetRequiredService<FabrCore.Core.FabrCoreFeatureState>() });
                    builder.Services.AddSingleton<FabrCore.Sdk.IFabrCoreRegistry>(serviceProvider =>
                        new FabrCore.Sdk.FabrCoreRegistry(
                            serviceProvider.GetRequiredService<ILogger<FabrCore.Sdk.FabrCoreRegistry>>()) { Features = serviceProvider.GetRequiredService<FabrCore.Core.FabrCoreFeatureState>() });
                }
                else
                {
                    builder.Services.AddSingleton(serviceProvider =>
                        new FabrCore.Sdk.FabrCoreToolRegistry(
                            serviceProvider.GetRequiredService<ILogger<FabrCore.Sdk.FabrCoreToolRegistry>>(),
                            registryAssemblies) { Features = serviceProvider.GetRequiredService<FabrCore.Core.FabrCoreFeatureState>() });
                    builder.Services.AddSingleton<FabrCore.Sdk.IFabrCoreRegistry>(serviceProvider =>
                        new FabrCore.Sdk.FabrCoreRegistry(
                            serviceProvider.GetRequiredService<ILogger<FabrCore.Sdk.FabrCoreRegistry>>(),
                            registryAssemblies) { Features = serviceProvider.GetRequiredService<FabrCore.Core.FabrCoreFeatureState>() });
                }
                logger.LogDebug("FabrCoreToolRegistry added");
                logger.LogDebug("FabrCoreRegistry added");

                // Configure Embeddings
                builder.Services.AddSingleton<IEmbeddings, Embeddings>();

                // Configure typed entity storage over the configured Orleans grain storage provider.
                builder.Services.AddSingleton<OrleansEntityStorageProvider>();
                builder.Services.AddSingleton<IUserScopedFabrCoreStorageProvider>(sp =>
                    sp.GetRequiredService<OrleansEntityStorageProvider>());
                builder.Services.AddSingleton<FabrCore.Sdk.IPrincipalScopedFabrCoreStorageProvider>(sp =>
                    sp.GetRequiredService<OrleansEntityStorageProvider>());
                builder.Services.AddSingleton<IFabrCoreStorageProvider>(sp =>
                    sp.GetRequiredService<OrleansEntityStorageProvider>());
                builder.Services.AddSingleton<IFabrCoreSkillCatalogService, FabrCoreSkillCatalogService>();
                logger.LogDebug("FabrCore typed entity storage configured");

                // Configure File Storage
                builder.Services.Configure<FileStorageSettings>(
                    builder.Configuration.GetSection(FabrCore.Core.FabrCoreConfigurationKeys.FileStorageSection));
                builder.Services.AddSingleton<IFileStorageService, FileStorageService>();
                builder.Services.AddHostedService<FileCleanupBackgroundService>();
                logger.LogInformation("File storage services configured");

                // Configure Compaction
                builder.Services.AddSingleton<FabrCore.Sdk.CompactionService>();
                // Context limits providers state when rejecting an oversized prompt, shared by every agent on the silo.
                builder.Services.AddSingleton<FabrCore.Sdk.ModelContextLimitRegistry>();
                logger.LogDebug("CompactionService added");

                // Configure Agent Management Provider (pluggable — default is Orleans grain-backed)
                builder.Services.AddSingleton(typeof(IAgentManagementProvider), options.AgentManagementProviderType);
                logger.LogDebug("AgentManagementProvider added: {ProviderType}", options.AgentManagementProviderType.Name);

                var database = Database.FabrCoreDatabaseOptions.Resolve(builder.Configuration);
                builder.Services.AddSingleton(database);
                Security.FabrCoreDataProtectionExtensions.AddFabrCoreDataProtection(builder.Services);
                builder.Services.AddSingleton(new FabrCore.Core.FabrCoreFeatureState(database.Enabled));
                builder.Services.Configure<FabrCoreAclOptions>(builder.Configuration.GetSection(FabrCoreAclOptions.SectionName));
                Database.FabrCoreDatabaseRegistration.AddServices(builder.Services, builder.Configuration, database, options.AclEvaluatorType);
                builder.Services.AddSingleton<FabrCore.Core.Acl.AclEnforcer>();
                builder.Services.AddSingleton<FabrCore.Host.Services.AclEnforcer>();

                // All FabrCore configuration now lives under the single "FabrCore" node. Legacy
                // root-level keys no longer bind — flag them so misconfiguration is not silent
                // (e.g. a root "Orleans" section would otherwise fall back to Localhost defaults).
                foreach (var (legacyKey, newKey) in new[]
                         {
                             ("Orleans", FabrCore.Core.FabrCoreConfigurationKeys.OrleansSection),
                             ("FileStorage", FabrCore.Core.FabrCoreConfigurationKeys.FileStorageSection),
                             ("Acl", FabrCoreAclOptions.SectionName),
                         })
                {
                    if (builder.Configuration.GetSection(legacyKey).GetChildren().Any())
                    {
                        logger.LogWarning(
                            "Root configuration section '{LegacyKey}' no longer binds and is IGNORED — move it under the " +
                            "FabrCore element as '{NewKey}'.", legacyKey, newKey);
                    }
                }
                if (builder.Configuration["FabrCoreHostUrl"] is not null)
                {
                    logger.LogWarning(
                        "Root configuration key 'FabrCoreHostUrl' no longer binds and is IGNORED — move it under the " +
                        "FabrCore element as '{NewKey}'.", FabrCore.Core.FabrCoreConfigurationKeys.HostUrl);
                }
                if (builder.Configuration
                    .GetSection($"{Configuration.CloudServerOptions.SectionName}:RemoteAdministration")
                    .GetChildren().Any())
                {
                    logger.LogWarning(
                        "'{LegacySection}' no longer binds and is IGNORED — configure '{NewSection}:Enabled' instead.",
                        $"{Configuration.CloudServerOptions.SectionName}:RemoteAdministration",
                        Configuration.RemoteAdministrationOptions.SectionName);
                }

                // Configure Security Audit provider (default in-memory so denials are visible
                // out of the box; UseNullAuditProvider() opts out).
                builder.Services.Configure<FabrCore.Core.Auditing.AuditOptions>(
                    builder.Configuration.GetSection(FabrCore.Core.Auditing.AuditOptions.SectionName));
                var auditProviderType = database.Enabled && options.AuditProviderType == typeof(InMemoryAuditProvider)
                    ? typeof(Database.SqlAuditProvider) : options.AuditProviderType;
                builder.Services.AddSingleton(typeof(FabrCore.Core.Auditing.IAuditProvider), sp => sp.GetRequiredService(auditProviderType));
                if (auditProviderType != typeof(Database.SqlAuditProvider)) builder.Services.AddSingleton(auditProviderType);
                logger.LogInformation("Security audit provider: {ProviderType}", auditProviderType.Name);

                // Bind tunable options (see FabrCoreHostOptions / AgentGrainOptions / PrincipalGrainOptions).
                builder.Services.Configure<Configuration.FabrCoreHostOptions>(
                    builder.Configuration.GetSection(Configuration.FabrCoreHostOptions.SectionName));
                builder.Services.AddOptions<Configuration.FabrCoreWebSocketOptions>()
                    .Bind(builder.Configuration.GetSection(Configuration.FabrCoreWebSocketOptions.SectionName))
                    .ValidateOnStart();
                builder.Services.TryAddEnumerable(
                    ServiceDescriptor.Singleton<Microsoft.Extensions.Options.IValidateOptions<Configuration.FabrCoreWebSocketOptions>,
                        Configuration.FabrCoreWebSocketOptionsValidator>());
                builder.Services.AddOptions<Configuration.GatewayDiscoveryOptions>()
                    .Configure(discovery =>
                        discovery.RequireOrleansTls = !builder.Environment.IsDevelopment())
                    .Bind(builder.Configuration.GetSection(Configuration.GatewayDiscoveryOptions.SectionName))
                    .ValidateOnStart();
                builder.Services.TryAddEnumerable(
                    ServiceDescriptor.Singleton<Microsoft.Extensions.Options.IValidateOptions<Configuration.GatewayDiscoveryOptions>,
                        Configuration.GatewayDiscoveryOptionsValidator>());
                builder.Services.TryAddSingleton<Services.IGatewayDiscoverySource, Services.GatewayDiscoverySource>();
                builder.Services.AddOptions<Configuration.CloudServerOptions>()
                    .Bind(builder.Configuration.GetSection(Configuration.CloudServerOptions.SectionName))
                    .ValidateOnStart();
                builder.Services.TryAddEnumerable(
                    ServiceDescriptor.Singleton<Microsoft.Extensions.Options.IValidateOptions<Configuration.CloudServerOptions>,
                        Configuration.CloudServerOptionsValidator>());
                builder.Services.AddOptions<Configuration.RemoteAdministrationOptions>()
                    .Bind(builder.Configuration.GetSection(Configuration.RemoteAdministrationOptions.SectionName))
                    .PostConfigure(remote =>
                        remote.HostUrl = builder.Configuration[FabrCore.Core.FabrCoreConfigurationKeys.HostUrl])
                    .ValidateOnStart();
                builder.Services.TryAddEnumerable(
                    ServiceDescriptor.Singleton<Microsoft.Extensions.Options.IValidateOptions<Configuration.RemoteAdministrationOptions>,
                        Configuration.RemoteAdministrationOptionsValidator>());
                builder.Services.Configure<Configuration.AgentGrainOptions>(
                    builder.Configuration.GetSection(Configuration.AgentGrainOptions.SectionName));
                builder.Services.Configure<Configuration.PrincipalGrainOptions>(
                    builder.Configuration.GetSection(Configuration.PrincipalGrainOptions.SectionName));
                builder.Services.Configure<Configuration.PrincipalContextOptions>(
                    builder.Configuration.GetSection(Configuration.PrincipalContextOptions.SectionName));
                builder.Services.Configure<Configuration.PrincipalDeliveryOptions>(
                    builder.Configuration.GetSection(Configuration.PrincipalDeliveryOptions.SectionName));

                // Pluggable WebSocket authentication and principal resolution. The default
                // uses authenticated one-time tickets; hosts still own identity-provider setup.
                builder.Services.TryAddSingleton<WebSocket.IWebSocketPrincipalResolver, WebSocket.DefaultWebSocketPrincipalResolver>();
                builder.Services.TryAddSingleton<WebSocket.WebSocketTicketService>();
                builder.Services.TryAddSingleton<WebSocket.IWebSocketTicketService>(sp =>
                    sp.GetRequiredService<WebSocket.WebSocketTicketService>());
                builder.Services.TryAddSingleton<WebSocket.IWebSocketAuthenticator, WebSocket.DefaultWebSocketAuthenticator>();

                // Token cost calculator — default reads FabrCore:ModelPricing from config. Hosts
                // can register their own ITokenCostCalculator for dynamic pricing.
                builder.Services.TryAddSingleton<FabrCore.Core.Monitoring.ITokenCostCalculator, Services.ConfigurableTokenCostCalculator>();

                logger.LogDebug("FabrCore runtime options bound");

                // Configure Agent Message Monitor (opt-in — disabled by default)
                // Register LlmCaptureOptions as a singleton so the monitor and
                // TokenTrackingChatClient can pick it up via DI.
                builder.Services.AddSingleton(options.LlmCaptureOptions);
                builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(options.VerifiableExecutionOptions));

                if (string.Equals(builder.Configuration["FabrCore:Monitoring:Provider"], "sql", StringComparison.OrdinalIgnoreCase))
                {
                    if (!database.Enabled) throw new InvalidOperationException("SQL monitoring requires the FabrCore operational database to be configured.");
                    builder.Services.AddSingleton<Database.SqlAgentMessageMonitor>();
                    builder.Services.AddSingleton<IAgentMessageMonitor>(sp => sp.GetRequiredService<Database.SqlAgentMessageMonitor>());
                    builder.Services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<Database.SqlAgentMessageMonitor>());
                }
                else if (options.AgentMessageMonitorType is not null)
                {
                    builder.Services.AddSingleton(typeof(IAgentMessageMonitor), options.AgentMessageMonitorType);
                    logger.LogInformation("AgentMessageMonitor enabled: {MonitorType}", options.AgentMessageMonitorType.Name);
                }
                else
                {
                    builder.Services.AddSingleton<IAgentMessageMonitor, NullAgentMessageMonitor>();
                    logger.LogDebug("AgentMessageMonitor not configured — monitoring disabled");
                }

                var evidenceStoreType = database.Enabled && options.VerifiableExecutionStoreType == typeof(InMemoryVerifiableExecutionStore)
                    ? typeof(Database.SqlVerifiableExecutionStore) : options.VerifiableExecutionStoreType;
                builder.Services.AddSingleton(typeof(IVerifiableExecutionStore), sp => sp.GetRequiredService(evidenceStoreType));
                if (evidenceStoreType != typeof(Database.SqlVerifiableExecutionStore)) builder.Services.AddSingleton(evidenceStoreType);
                builder.Services.AddSingleton(typeof(IVerifiableExecutionSigner), options.VerifiableExecutionSignerType);
                builder.Services.AddSingleton<IVerifiableExecutionVerifier, VerifiableExecutionVerifier>();
                builder.Services.AddSingleton<VerifiableExecutionRecorder>();
                builder.Services.AddSingleton<IVerifiableExecutionContext>(sp =>
                    sp.GetRequiredService<VerifiableExecutionRecorder>());
                logger.LogInformation(
                    "Verifiable execution {State} (Store={StoreType}, Signer={SignerType})",
                    options.VerifiableExecutionOptions.Enabled ? "enabled" : "disabled",
                    evidenceStoreType.Name,
                    options.VerifiableExecutionSignerType.Name);

                // Agent2Agent (A2A) endpoints. Available to every deployment and inert until
                // A2A:Enabled is true, so publishing agents to external orchestrators is a
                // configuration change rather than a dependency change.
                builder.AddA2A(options.A2AConfigure);

                // Configure Agent Service
                builder.Services.AddSingleton<IFabrCoreAgentService, FabrCoreAgentService>();
                builder.Services.TryAddSingleton<IPrincipalContextStore, PrincipalContextStore>();
                builder.Services.TryAddSingleton<IPrincipalMessageDeliveryCompletion, PrincipalMessageDeliveryCompletion>();
                builder.Services.TryAddSingleton<PrincipalMessageRelayDispatcher>();
                logger.LogDebug("FabrCoreAgentService added");

                // Configure Agent Registry Cleanup
                builder.Services.AddHostedService<AgentRegistryCleanupService>();
                logger.LogInformation("Agent registry cleanup service configured");

                // Configure Health Checks (wired to endpoints in UseFabrCoreServer).
                // "live" = process is up; "ready" = Orleans cluster client usable.
                builder.Services.AddHealthChecks()
                    .AddCheck<Services.OrleansClusterHealthCheck>(
                        "orleans-cluster",
                        tags: new[] { "ready" });
                logger.LogDebug("Health checks registered");

                logger.LogInformation("FabrCore services added successfully");
                activity?.SetStatus(ActivityStatusCode.Ok);

                return builder;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error adding FabrCore services");
                activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                activity?.AddException(ex);
                ErrorCounter.Add(1, new KeyValuePair<string, object?>("error.type", "services_add_failed"));
                throw;
            }
        }

        /// <summary>
        /// Loads the configured application assembly and any explicitly supplied extra assemblies
        /// before registry or Orleans application-part discovery occurs.
        /// </summary>
        internal static IReadOnlyList<Assembly> LoadApplicationAssemblies(
            string? applicationName,
            IEnumerable<Assembly>? additionalAssemblies)
        {
            var assemblies = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

            static string GetAssemblyKey(Assembly assembly) =>
                assembly.FullName ?? assembly.GetName().Name ?? assembly.ToString();

            void AddAssembly(Assembly assembly)
            {
                var loadedAssembly = assembly.IsDynamic
                    ? assembly
                    : Assembly.Load(assembly.GetName());
                assemblies.TryAdd(GetAssemblyKey(loadedAssembly), loadedAssembly);
            }

            Assembly? applicationAssembly = null;
            if (!string.IsNullOrWhiteSpace(applicationName))
            {
                applicationAssembly = Assembly.Load(new AssemblyName(applicationName));
                AddAssembly(applicationAssembly);
            }
            else if (Assembly.GetEntryAssembly() is { } entryAssembly)
            {
                applicationAssembly = entryAssembly;
                AddAssembly(entryAssembly);
            }

            // References are present in the application's dependency context even when the app
            // refers to their FabrCore agents only by alias string. Load project outputs plus
            // packages that directly use FabrCore.Sdk/Core so normal referenced agent, plugin,
            // and tool assemblies need no type-marker registration.
            if (applicationAssembly is not null && DependencyContext.Load(applicationAssembly) is { } dependencyContext)
            {
                foreach (var library in dependencyContext.RuntimeLibraries.Where(library =>
                    string.Equals(library.Type, "project", StringComparison.OrdinalIgnoreCase) ||
                    library.Dependencies.Any(dependency =>
                        string.Equals(dependency.Name, "FabrCore.Sdk", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(dependency.Name, "FabrCore.Core", StringComparison.OrdinalIgnoreCase))))
                {
                    foreach (var assemblyName in library.GetDefaultAssemblyNames(dependencyContext))
                    {
                        try
                        {
                            AddAssembly(Assembly.Load(assemblyName));
                        }
                        catch (FileNotFoundException)
                        {
                            // Optional or platform-specific runtime assets can be absent. They are
                            // not FabrCore discovery candidates in this deployment.
                        }
                        catch (FileLoadException)
                        {
                            // Preserve startup compatibility with project outputs that cannot be
                            // loaded in the current runtime context.
                        }
                        catch (BadImageFormatException)
                        {
                            // Ignore native or otherwise non-managed project runtime assets.
                        }
                    }
                }
            }

            foreach (var assembly in additionalAssemblies ?? [])
            {
                AddAssembly(assembly);
            }

            return assemblies.Values.ToArray();
        }

        internal static void ConfigureTimeProvider(IServiceCollection services, FabrCoreServerOptions.TimeProviderRegistration registration)
        {
            if (registration.Instance is not null)
            {
                services.RemoveAll<TimeProvider>();

                var provider = registration.Instance;
                var providerType = provider.GetType();
                if (providerType != typeof(TimeProvider))
                {
                    services.RemoveAll(providerType);
                    services.AddSingleton(providerType, provider);
                }

                services.AddSingleton<TimeProvider>(provider);
                return;
            }

            if (registration.ImplementationType is not null)
            {
                services.RemoveAll<TimeProvider>();
                services.RemoveAll(registration.ImplementationType);
                services.AddSingleton(registration.ImplementationType);
                services.AddSingleton(typeof(TimeProvider), sp => sp.GetRequiredService(registration.ImplementationType));
                return;
            }

            services.TryAddSingleton(TimeProvider.System);
        }

        /// <summary>
        /// Configures a complete FabrCore server with Orleans silo using <see cref="OrleansClusterOptions"/> from configuration.
        /// <para>
        /// This is the simple path — it calls <see cref="AddFabrCoreServices"/> and configures Orleans internally.
        /// For full Orleans control, use <see cref="AddFabrCoreServices"/> + <c>builder.UseOrleans()</c> +
        /// <see cref="FabrCoreSiloBuilderExtensions.AddFabrCore"/> instead.
        /// </para>
        /// </summary>
        public static WebApplicationBuilder AddFabrCoreServer(this WebApplicationBuilder builder, FabrCoreServerOptions? options = null)
        {
            using var activity = ActivitySource.StartActivity("AddFabrCoreServer", ActivityKind.Internal);
            options ??= new FabrCoreServerOptions();

            activity?.SetTag("options.assembly_count", options.AdditionalAssemblies.Count);
            activity?.SetTag("environment", builder.Environment.EnvironmentName);

            // Create a temporary logger factory to log during setup
            using var loggerFactory = LoggerFactory.Create(loggingBuilder =>
            {
                loggingBuilder.AddConsole();
            });
            var logger = loggerFactory.CreateLogger("FabrCore.Host.Extensions");

            logger.LogInformation("Adding FabrCore server - Environment: {Environment}", builder.Environment.EnvironmentName);
            logger.LogDebug("Additional assemblies to load: {AssemblyCount}", options.AdditionalAssemblies.Count);

            try
            {
                // Register non-Orleans services
                builder.AddFabrCoreServices(options);

                // Load Orleans cluster options from configuration
                var orleansOptions = builder.Configuration
                    .GetSection(OrleansClusterOptions.SectionName)
                    .Get<OrleansClusterOptions>() ?? new OrleansClusterOptions();

                Database.FabrCoreDatabaseOptions.Resolve(builder.Configuration)
                    .ApplyOrleansDefaults(orleansOptions, builder.Configuration, options.OrleansProvider);

                logger.LogInformation("Orleans clustering mode: {ClusteringMode}", orleansOptions.ClusteringMode);
                activity?.SetTag("orleans.clustering_mode", orleansOptions.ClusteringMode.ToString());

                // Resolve the Orleans provider for the configured mode.
                var orleansProvider = ResolveOrleansProvider(options, orleansOptions, logger);
                var runtime = builder.Services.First(d => d.ServiceType == typeof(Configuration.Cloud.RuntimeConfigurationState))
                    .ImplementationInstance as Configuration.Cloud.RuntimeConfigurationState;
                runtime!.ResolveInfrastructure = config =>
                {
                    var resolved = config.GetSection(OrleansClusterOptions.SectionName).Get<OrleansClusterOptions>() ?? new();
                    Database.FabrCoreDatabaseOptions.Resolve(config).ApplyOrleansDefaults(resolved, config, options.OrleansProvider);
                    return new Dictionary<string, string?>
                    {
                        ["FabrCore:Orleans:ClusteringMode"] = resolved.ClusteringMode.ToString(),
                        ["FabrCore:Orleans:ClusterId"] = resolved.ClusterId,
                        ["FabrCore:Orleans:ServiceId"] = resolved.ServiceId,
                        ["FabrCore:Orleans:ConnectionString"] = resolved.ConnectionString,
                        ["FabrCore:Orleans:StorageConnectionString"] = resolved.EffectiveStorageConnectionString
                    };
                };
                runtime.CaptureInfrastructure = (services, state) => Configuration.Cloud.BuiltInRuntimeObservations.CaptureOrleans(services, state);

                // Let the provider auto-provision its backing resources (SQL tables,
                // Azure tables/containers/queues, ...) before the silo starts.
                if (orleansOptions.AutoInitDatabase)
                {
                    orleansProvider.Initialize(orleansOptions, builder.Configuration, logger);
                }

                try
                {
                    builder.UseOrleans(siloBuilder =>
                    {
                        using var orleansActivity = ActivitySource.StartActivity("ConfigureOrleans", ActivityKind.Internal);
                        logger.LogInformation("Configuring Orleans silo");

                        orleansProvider.ConfigureSilo(siloBuilder, orleansOptions, builder.Configuration, logger);

                        // Provider-neutral Orleans configuration (notably transport mTLS) must
                        // be applied after the provider and before the silo is finalized.
                        options.PostConfigureOrleans?.Invoke(siloBuilder);

                        logger.LogInformation("Orleans clustering, persistence, reminders, and streaming configured");

                        // Register FabrCore grain assemblies
                        siloBuilder.AddFabrCore(options.AdditionalAssemblies);

                        orleansActivity?.SetStatus(ActivityStatusCode.Ok);
                    });
                }
                catch (System.IO.FileNotFoundException ex) when (ex.FileName?.StartsWith("Orleans.", StringComparison.Ordinal) == true)
                {
                    // Orleans application-part discovery expands [assembly: ApplicationPart("...")]
                    // attributes with AssemblyLoadContext.LoadFromAssemblyName and no error handling.
                    // The Orleans source generator bakes those attributes into every assembly compiled
                    // while a provider assembly was in its compile closure — so assemblies built against
                    // FabrCore.Host 1.0.x (which bundled the SQL Server and Azure Storage providers)
                    // permanently demand those assemblies even though this deployment no longer ships them.
                    throw new InvalidOperationException(
                        $"Orleans failed to load assembly '{ex.FileName}' while configuring the silo. " +
                        "This usually means an assembly in this application (or one of its NuGet dependencies) was " +
                        "compiled against FabrCore.Host 1.0.x, which bundled the Orleans SQL Server and Azure Storage " +
                        "providers. Orleans bakes ApplicationPart references to those provider assemblies into every " +
                        "consuming assembly at compile time. Fix: rebuild all FabrCore-dependent projects and packages " +
                        "against FabrCore.Host 1.1.0 or later. Workaround: reference the provider package that supplies " +
                        "the missing assembly (FabrCore.Host.SqlServer for AdoNet, FabrCore.Host.AzureStorage for Azure).",
                        ex);
                }

                ServerConfiguredCounter.Add(1,
                    new KeyValuePair<string, object?>("environment", builder.Environment.EnvironmentName),
                    new KeyValuePair<string, object?>("assemblies.count", options.AdditionalAssemblies.Count));

                logger.LogInformation("FabrCore server added successfully");
                activity?.SetStatus(ActivityStatusCode.Ok);

                return builder;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error adding FabrCore server");
                activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                activity?.AddException(ex);
                ErrorCounter.Add(1, new KeyValuePair<string, object?>("error.type", "server_add_failed"));
                throw;
            }
        }

        /// <summary>
        /// Obsolete alias for AddFabrCoreServer. Use AddFabrCoreServer instead.
        /// </summary>
        [Obsolete("Use AddFabrCoreServer instead.")]
        public static WebApplicationBuilder AddFabrCoreStandaloneServer(this WebApplicationBuilder builder, FabrCoreServerOptions? options = null)
            => AddFabrCoreServer(builder, options);

        /// <summary>
        /// Resolves the Orleans provider for the configured clustering mode.
        /// Localhost is handled by the built-in <see cref="LocalhostOrleansProvider"/>.
        /// </summary>
        private static IFabrCoreOrleansProvider ResolveOrleansProvider(
            FabrCoreServerOptions options, OrleansClusterOptions orleansOptions, ILogger logger)
        {
            var mode = orleansOptions.ClusteringMode;

            if (mode == ClusteringMode.Localhost)
            {
                if (options.OrleansProvider is not null && options.OrleansProvider.Mode != ClusteringMode.Localhost)
                {
                    logger.LogWarning(
                        "Orleans provider {ProviderType} is registered but FabrCore:Orleans:ClusteringMode is 'Localhost' — the provider is ignored. " +
                        "Set FabrCore:Orleans:ClusteringMode to '{Mode}' to use it.",
                        options.OrleansProvider.GetType().Name, options.OrleansProvider.Mode);
                }
                return options.OrleansProvider?.Mode == ClusteringMode.Localhost
                    ? options.OrleansProvider
                    : new LocalhostOrleansProvider();
            }

            if (options.OrleansProvider is not null)
            {
                if (options.OrleansProvider.Mode != mode)
                {
                    throw new InvalidOperationException(
                        $"The registered Orleans provider '{options.OrleansProvider.GetType().Name}' handles mode " +
                        $"'{options.OrleansProvider.Mode}' but FabrCore:Orleans:ClusteringMode is '{mode}'.");
                }
                return options.OrleansProvider;
            }

            if (mode == ClusteringMode.SqlServer) return new SqlServer.SqlServerOrleansProvider();

            // Convention-based discovery: an assembly named FabrCore.Host.<Mode> containing a
            // public parameterless IFabrCoreOrleansProvider implementation. Referencing the
            // provider package and setting FabrCore:Orleans:ClusteringMode is all a host needs to do.
            var assemblyName = $"FabrCore.Host.{mode}";
            try
            {
                var assembly = Assembly.Load(assemblyName);
                var providerType = assembly.GetExportedTypes().FirstOrDefault(t =>
                    !t.IsAbstract &&
                    typeof(IFabrCoreOrleansProvider).IsAssignableFrom(t) &&
                    t.GetConstructor(Type.EmptyTypes) is not null);

                if (providerType is not null)
                {
                    var provider = (IFabrCoreOrleansProvider)Activator.CreateInstance(providerType)!;
                    if (provider.Mode == mode)
                    {
                        logger.LogInformation("Orleans provider {ProviderType} auto-discovered from {Assembly}",
                            providerType.Name, assemblyName);
                        return provider;
                    }
                }
            }
            catch (Exception ex) when (ex is System.IO.FileNotFoundException or System.IO.FileLoadException or BadImageFormatException)
            {
                // Assembly not referenced — fall through to the guidance below.
            }

            throw new InvalidOperationException(
                $"FabrCore:Orleans:ClusteringMode is '{mode}' but no Orleans provider for that mode is available. " +
                $"Reference the '{assemblyName}' NuGet package (it is auto-discovered), or register a provider " +
                $"explicitly via FabrCoreServerOptions.UseOrleansProvider (e.g. options.Use{mode}()).");
        }
    }
}
