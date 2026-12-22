using System.ComponentModel;
using FabrCore.Sdk;

/// <summary>
/// {{PLUGIN_DESCRIPTION}}
/// </summary>
[PluginAlias("{{PLUGIN_ALIAS}}")]
[Description("{{PLUGIN_DESCRIPTION}}")]
[FabrCoreCapabilities("{{PLUGIN_CAPABILITIES}}")]
[FabrCoreNote("{{PLUGIN_NOTE}}")]
public sealed class {{PLUGIN_NAME}} : FabrCorePlugin
{
    [Description("{{TOOL_DESCRIPTION}}")]
    public string {{TOOL_NAME}}(
        [Description("{{PARAM_DESCRIPTION}}")] string input)
    {
        // Replace this example with your tool logic. For authenticated calls
        // see fabrcore-connections/assets/GraphMailPlugin.cs.
        return GetSetting("Prefix", "") + input;
    }
}

// Register in AgentConfiguration:
// {
//   "Plugins": ["{{PLUGIN_ALIAS}}"],
//   "Args": {
//     "{{PLUGIN_ALIAS}}:Prefix": "Result: "
//   }
// }
