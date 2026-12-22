using System;
using System.Net.Mail;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FabrCore.Sdk;

[PluginAlias("mail")]
public sealed class GraphMailPlugin : FabrCorePlugin
{
    private string _mailbox = null!;

    protected override Task OnInitializeAsync()
    {
        var mailbox = GetRequiredSetting("Mailbox");
        if (!MailAddress.TryCreate(mailbox, out var address) || address.Address != mailbox)
            throw new InvalidOperationException("Set mail:Mailbox to the approved mailbox UPN.");
        _mailbox = mailbox;
        return Task.CompletedTask;
    }

    [System.ComponentModel.Description("Get the arrival time of the newest message in the configured inbox.")]
    public async Task<string> LatestInboxArrival(CancellationToken ct)
    {
        using var graph = await Connections.GetHttpClientAsync("mail", "graph", ct);
        var path = $"users/{Uri.EscapeDataString(_mailbox)}/mailFolders/inbox/messages" +
                   "?$select=receivedDateTime&$orderby=receivedDateTime%20desc&$top=1";
        using var response = await graph.GetAsync(path, ct);
        if (!response.IsSuccessStatusCode) return $"Graph returned HTTP {(int)response.StatusCode}.";
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var messages = json.RootElement.GetProperty("value");
        if (messages.GetArrayLength() == 0) return "Inbox is empty.";
        var received = messages[0].GetProperty("receivedDateTime").GetDateTimeOffset();
        return $"Latest arrival: {received:O}";
    }
}
