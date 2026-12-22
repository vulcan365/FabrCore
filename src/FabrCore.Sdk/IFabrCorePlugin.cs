using FabrCore.Core;

namespace FabrCore.Sdk
{
    /// <summary>Plugin initialization contract. Derive from <see cref="FabrCorePlugin"/> for built-in agent services and settings.</summary>
    public interface IFabrCorePlugin
    {
        /// <summary>
        /// Initializes one plugin instance. When a proxy resolves the plugin, the provider supplies
        /// <see cref="IFabrCoreAgentHost"/> and the owning proxy's <see cref="FabrCore.Connections.IAgentConnections"/>.
        /// Resolve the facade here and request clients during tool calls. The host may have connections disabled.
        /// Direct registry calls do not create an agent-bound facade.
        /// </summary>
        Task InitializeAsync(AgentConfiguration config, IServiceProvider serviceProvider);
    }
}
