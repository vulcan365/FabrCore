
namespace FabrCore.Sdk
{
    /// <summary>
    /// Registers a static tool. An agent proxy binds parameters of type
    /// <see cref="FabrCore.Connections.IAgentConnections"/> to its own connections
    /// and omits them from the model's input schema.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
    public sealed class ToolAliasAttribute : Attribute
    {
        public string Alias { get; }
        public ToolAliasAttribute(string alias)
        {
            Alias = alias?.Trim() ?? string.Empty;
        }
    }
}
