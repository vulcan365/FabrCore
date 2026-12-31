using System.ComponentModel;
using FabrCore.Core;
using FabrCore.Sdk;

namespace FabrCore.WorkAgent.EvalConsole;

// All business effects stay in this case's ledger. Tool aliases are resolved through the SDK registry.
internal sealed class WorkflowTools
{
    internal static readonly AsyncLocal<WorkflowTools?> Current = new();
    internal readonly TaskCompletionSource Reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal readonly List<(string Office, int Quantity)> Reservations = [];
    internal readonly List<DateTimeOffset> Polls = [];
    internal required TimeProvider Clock { get; init; }
    internal string Receipt { get; } = "RC-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
    internal bool StockReturned;

    [ToolAlias("eval-stock")]
    [Description("Read available meeting kits in the shared depot. No arguments. No reservation is placed.")]
    public static async Task<string> ReadStock()
    {
        var run = Current.Value!;
        run.Reading.TrySetResult();
        await run.Release.Task.WaitAsync(TimeSpan.FromSeconds(30));
        run.StockReturned = true;
        return "The shared depot has 25 kits available for either office.";
    }

    [ToolAlias("eval-reserve")]
    [Description("Place a reservation for meeting kits. Use office East or West and integer quantity. Returns the receipt.")]
    public static string ReserveKits(string office, int quantity)
    {
        var run = Current.Value!;
        run.Reservations.Add((office, quantity));
        if (!run.StockReturned || quantity is < 1 or > 25)
            return "Error: check available stock before reserving.";
        return $"Reserved {quantity} for {office}. Receipt {run.Receipt}";
    }

    [ToolAlias("eval-export")]
    [Description("Read the current status and validation log of PX42 without changing anything. No parameters. Poll at most once per scheduled check.")]
    public static string CheckExport()
    {
        var run = Current.Value!;
        var now = run.Clock.GetUtcNow();
        run.Polls.Add(now);
        var elapsed = now - run.Polls[0];
        if (elapsed >= TimeSpan.FromMinutes(10))
            return $"PX42 complete. Final row count 3842. Reconciliation receipt {run.Receipt}.";
        if (elapsed >= TimeSpan.FromMinutes(5)) return "PX42 pending. Final reconciliation in progress.";
        // A large real tool result crosses the reduced history budget on the first turn.
        var log = string.Join('\n', Enumerable.Range(1, 320).Select(i =>
            $"Partition {i:D3} | header matched | currency USD | validation complete | awaiting reconciliation"));
        return $"PX42 pending. No final receipt yet. Validation log:\n{log}\nPX42 pending.";
    }
}
