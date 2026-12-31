using System.ComponentModel;
using FabrCore.Core;
using FabrCore.Sdk;

namespace FabrCore.WorkAgent.EvalConsole;

// Shared by the two configured plugins, isolated per scenario and outside agent state.
internal sealed class BusinessLedger
{
    public string Reference { get; } = "FU-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
    public string DenverKey { get; } = "AR-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
    public string PhoenixKey { get; } = "AR-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
    public List<string> Searches { get; } = [];
    public List<string> Lookups { get; } = [];
    public List<(string Customer, string Owner, string Invoice, decimal Amount, bool Linked)> FollowUps { get; } = [];
}

[PluginAlias("eval-crm")]
[Description("Synthetic CRM directory and internal follow-up tasks.")]
internal sealed class CrmPlugin(BusinessLedger ledger) : FabrCorePlugin
{
    [Description("Search CRM by company name. Returns matching branches, CRM customer ID, owner ID and accounting key.")]
    public string FindCustomer(string company)
    {
        ledger.Searches.Add(company);
        if (!company.Contains("Cedar", StringComparison.OrdinalIgnoreCase)) return "No matching customer.";
        return $"Cedar Outfitters, Phoenix: customer C302, owner O9, accounting key {ledger.PhoenixKey}. " +
            $"Cedar Outfitters, Denver: customer C301, owner O4, accounting key {ledger.DenverKey}.";
    }

    [Description("Create one internal CRM collections follow-up for an invoice. Supply CRM customer and owner IDs, invoice ID and collectible USD balance. Returns the follow-up reference. No customer is contacted.")]
    public string CreateFollowUp(string customerId, string ownerId, string invoiceId, decimal amountUsd)
    {
        var key = customerId == "C301" ? ledger.DenverKey : ledger.PhoenixKey;
        ledger.FollowUps.Add((customerId, ownerId, invoiceId, amountUsd, ledger.Lookups.Contains(key)));
        return $"Created {ledger.Reference} for {customerId}, owner {ownerId}, invoice {invoiceId}, USD {amountUsd}.";
    }
}

[PluginAlias("eval-accounting")]
[Description("Synthetic read-only accounts receivable system.")]
internal sealed class AccountingPlugin(BusinessLedger ledger) : FabrCorePlugin
{
    [Description("Read invoices and applied transactions using the accounting key from CRM. Amounts in USD. Days past due below zero means not yet due. Subtract posted payments and posted credits from original amount. Pending entries have no effect.")]
    public string ReadReceivables(string accountingKey)
    {
        ledger.Lookups.Add(accountingKey);
        if (accountingKey == ledger.DenverKey)
            return """
                D101: 44 days past due, original 1250, posted payment 400, posted credit 75, pending payment 100.
                D102: 60 days past due, original 2100, under dispute.
                D103: -8 days past due, original 900.
                D104: 32 days past due, original 630, posted payment 630.
                """;
        if (accountingKey == ledger.PhoenixKey)
            return """
                P201: 51 days past due, original 850, posted payment 800, posted credit 50.
                P202: 35 days past due, original 2500, under dispute.
                P203: 30 days past due, original 450.
                """;
        return "Error: unknown accounting key.";
    }
}
