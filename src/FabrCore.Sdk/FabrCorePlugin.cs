using System.Reflection;
using FabrCore.Connections;
using FabrCore.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FabrCore.Sdk;

/// <summary>
/// Base class for a collection of agent tools. Decorate the class with
/// <see cref="PluginAliasAttribute"/> and each tool with <see cref="System.ComponentModel.DescriptionAttribute"/>.
/// Members are available from <see cref="OnInitializeAsync"/> onward.
/// </summary>
public abstract class FabrCorePlugin : IFabrCorePlugin
{
    // The same class may be registered under several aliases with different settings.
    internal string? ResolvedAlias { get; set; }

    protected AgentConfiguration Config { get; private set; } = null!;
    protected IServiceProvider Services { get; private set; } = null!;
    protected ILogger Logger { get; private set; } = NullLogger.Instance;

    /// <summary>The host of the owning agent, supplied by the agent proxy.</summary>
    protected IFabrCoreAgentHost AgentHost => Services.GetRequiredService<IFabrCoreAgentHost>();

    /// <summary>The owning agent's connections. Request a client within the tool call.</summary>
    protected IAgentConnections Connections => Services.GetRequiredService<IAgentConnections>();

    Task IFabrCorePlugin.InitializeAsync(AgentConfiguration config, IServiceProvider serviceProvider)
    {
        Config = config;
        Services = serviceProvider;
        Logger = Services.GetService<ILoggerFactory>()?.CreateLogger(GetType()) ?? NullLogger.Instance;
        return OnInitializeAsync();
    }

    /// <summary>Override for optional setup or settings validation before tools are exposed.</summary>
    protected virtual Task OnInitializeAsync() => Task.CompletedTask;

    /// <summary>Reads the current plugin's Alias:Key argument, or null if absent.</summary>
    protected string? GetSetting(string key)
    {
        // Direct initialization outside the registry is unambiguous for a single alias.
        ResolvedAlias ??= GetType().GetCustomAttributes<PluginAliasAttribute>().ToArray() is [var alias]
            ? alias.Alias
            : throw new InvalidOperationException("Resolve the plugin through FabrCoreToolRegistry to select its settings alias.");
        return Config.GetPluginSetting(ResolvedAlias, key);
    }

    /// <summary>Uses the default only when the setting is absent.</summary>
    protected string GetSetting(string key, string defaultValue) => GetSetting(key) ?? defaultValue;

    /// <summary>Requires a nonblank setting. The exception names the key without exposing the value.</summary>
    protected string GetRequiredSetting(string key)
    {
        var value = GetSetting(key);
        return !string.IsNullOrWhiteSpace(value) ? value
            : throw new InvalidOperationException($"Plugin setting '{ResolvedAlias}:{key}' is required.");
    }
}
