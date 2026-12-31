using FabrCore.Core;

namespace FabrCore.Sdk.Agents;

// Persist only data. Timers, sessions and cancellation sources belong to the activation.
internal sealed class WorkState
{
    [System.Text.Json.Serialization.JsonRequired]
    public int Version { get; set; } = 1;
    [System.Text.Json.Serialization.JsonRequired]
    public string Generation { get; set; } = Guid.NewGuid().ToString("N");
    public bool Held { get; set; }
    public string? Current { get; set; }
    [System.Text.Json.Serialization.JsonRequired]
    public List<Objective> Jobs { get; set; } = [];
    public List<string> Handled { get; set; } = [];
    public List<AgentMessage> Outbox { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public Objective? Active => Jobs.Find(x => x.Id == Current);
}

internal sealed class Objective
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Owner { get; set; } = "";
    public string? Channel { get; set; }
    public string Goal { get; set; } = "";
    public List<string> Instructions { get; set; } = [];
    public List<SuppliedItem> SuppliedItems { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<string> Requests => Instructions.Take(1).Concat(Instructions.Skip(1).TakeLast(5));
    public string Status { get; set; } = "queued";
    public string? Question { get; set; }
    public string? PendingEdit { get; set; }
    public string? Focus { get; set; }
    public string? Final { get; set; }
    public bool PlanOnly { get; set; }
    public bool Reviewed { get; set; }
    public int Revision { get; set; }
    public int ListRevision { get; set; }
    public int Failures { get; set; }
    public DateTimeOffset? Due { get; set; }
    public DateTimeOffset? CheckAt { get; set; }
    public int? RepeatSeconds { get; set; }
    public int CheckNumber { get; set; }
    public string? CheckReason { get; set; }
    public string? CheckTool { get; set; }
    public TaskTracking? Plan { get; set; }
    public List<Invocation> Calls { get; set; } = [];
    public Dictionary<string, string[]> RetrievalHints { get; set; } = [];
    public List<string> Revisions { get; set; } = [];
    public List<string> Conversation { get; set; } = [];
    public string? Correction { get; set; }
    public bool Matches(Input input) => Owner == input.Sender && Channel == input.Channel;
    public bool Runnable => Status is "running" or "queued";
    public bool Finished => Status is "completed" or "cancelled";
    public WorkItem? TaskById(string? id) => Plan?.AllWork.Find(t => t.Id == id);
}

internal sealed class Invocation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string TaskId { get; set; } = "";
    public string Tool { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public DateTimeOffset? StartedAt { get; set; }
    public int CheckNumber { get; set; }
    public string? Receipt { get; set; }
    public bool RepeatSafe { get; set; }
    public bool Failed { get; set; }
}

internal sealed record Input(string Id, string Sender, string? Channel, string Text, string? Target, bool PlanOnly)
{
    public string Key => System.Text.Json.JsonSerializer.Serialize(new[] { Sender, Channel, Id });
}

internal sealed record SuppliedItem(string Id, string Fact);

internal sealed record Direction(string Intent, string? ObjectiveId = null, string? Reply = null,
    string? Change = null, bool Start = false, string? Outcome = null, string? PlanOnlyQuote = null,
    int? DelaySeconds = null, int? RepeatSeconds = null, SuppliedItem[]? SuppliedItems = null);

internal sealed record Assessment(bool Passed, string Reason, string? Answer = null);
