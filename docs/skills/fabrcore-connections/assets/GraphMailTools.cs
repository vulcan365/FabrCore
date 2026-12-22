using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FabrCore.Connections;
using FabrCore.Sdk;

public static class GraphMailTools
{
    [ToolAlias("has-mail-since")]
    [System.ComponentModel.Description("Check whether the approved inbox received mail since a given time.")]
    public static async Task<bool> HasMailSince(
        [System.ComponentModel.Description("Start time including UTC offset")] DateTimeOffset since,
        IAgentConnections connections, CancellationToken ct)
    {
        // Fixed at deployment. Use the plugin sample for a per-agent mailbox setting.
        const string mailbox = "user@test.com";
        using var graph = await connections.GetHttpClientAsync("$agent-identity", "graph", ct);
        var filter = Uri.EscapeDataString($"receivedDateTime ge {since.UtcDateTime:O}");
        var path = $"users/{Uri.EscapeDataString(mailbox)}/mailFolders/inbox/messages" +
                   $"?$filter={filter}&$select=id&$top=1";
        using var json = JsonDocument.Parse(await graph.GetStringAsync(path, ct));
        return json.RootElement.GetProperty("value").GetArrayLength() > 0;
    }
}
