using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace FabrCore.Sdk.Agents;

public partial class FabrCoreWorkAgent
{
    private readonly SemaphoreSlim dispatch = new(1, 1);
    private readonly AsyncLocal<string?> attempt = new();
    private volatile string? activeAttempt;

    // A roster delegate may itself use mutating tools. Journal its request like a local call.
    private sealed class RecordedDelegate(FabrCoreWorkAgent owner, AIAgent inner) : DelegatingAIAgent(inner)
    {
        protected override async Task<AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages,
            AgentSession? session = null, AgentRunOptions? options = null, CancellationToken cancellationToken = default)
        {
            var request = messages.ToArray();
            var instruction = string.Join("\n", request.Select(m => m.Text));
            var result = await owner.Invoke("delegate/" + Name, new() { ["request"] = instruction },
                async () => (await InnerAgent.RunAsync(request, session, options, cancellationToken)).Text, cancellationToken);
            return new AgentResponse([new ChatMessage(ChatRole.Assistant, result?.ToString()) { AuthorName = Name }]);
        }

        protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(IEnumerable<ChatMessage> messages,
            AgentSession? session = null, AgentRunOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await RunCoreAsync(messages, session, options, cancellationToken);
            foreach (var m in response.Messages) yield return new AgentResponseUpdate(m.Role, m.Contents) { AuthorName = Name };
        }
    }

    private sealed class RecordedTool(FabrCoreWorkAgent owner, AIFunction inner) : AIFunction
    {
        public override string Name => inner.Name;
        public override string Description => inner.Description;
        public override JsonElement JsonSchema => inner.JsonSchema;
        public override JsonElement? ReturnJsonSchema => inner.ReturnJsonSchema;
        public override IReadOnlyDictionary<string, object?> AdditionalProperties => inner.AdditionalProperties;
        public override MethodInfo? UnderlyingMethod => inner.UnderlyingMethod;
        public override JsonSerializerOptions JsonSerializerOptions => inner.JsonSerializerOptions;

        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            return await owner.Invoke(Name, arguments, () => inner.InvokeAsync(arguments, cancellationToken), cancellationToken);
        }
    }

    private async Task<object?> Invoke(string name, AIFunctionArguments args, Func<ValueTask<object?>> execute, CancellationToken ct)
    {
        await dispatch.WaitAsync(ct);
        try
        {
            if (attempt.Value == null || attempt.Value != activeAttempt) throw new OperationCanceledException(ct);
            return await Record(name, args, execute, ct);
        }
        finally { dispatch.Release(); }
    }

    private async Task<object?> Record(string name, AIFunctionArguments args, Func<ValueTask<object?>> execute, CancellationToken ct)
    {
        var job = state.Active ?? throw new InvalidOperationException("No active objective.");
        var id = job.Focus ?? throw new InvalidOperationException("No active work item.");
        var fingerprint = Convert.ToHexString(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(args.OrderBy(x => x.Key, StringComparer.Ordinal))));
        var safe = config.Args?.GetValueOrDefault("_WorkAgentRepeatSafeTools")?
            .Split(',', StringSplitOptions.TrimEntries).Contains(name, StringComparer.Ordinal) == true;
        // The optional status tool name may be absent, or the planner may have split
        // observation and scheduling into different tasks. The check survives both.
        var poll = job.CheckTool == name || safe && job.CheckTool == null &&
            (job.CheckReason != null || job.RepeatSeconds > 0);
        var prior = job.Calls.Where(c => c.Tool == name && c.Fingerprint == fingerprint &&
            (!poll && !safe || c.CheckNumber == job.CheckNumber)).ToList();
        if (job.Calls.Any(c => !c.RepeatSafe && c.Receipt == null))
            throw new InvalidOperationException("Unconfirmed previous action. Stop and ask for clarification.");
        if ((!safe || poll) && prior.LastOrDefault(c => !c.Failed) is { Receipt: { } receipt }) return receipt;
        if (prior.Count(c => c.TaskId == id) >= 4)
            throw new InvalidOperationException("Identical call limit reached. Change the approach.");
        if (dirty || interrupt || state.Held || pending) throw new OperationCanceledException(ct);
        var key = $"{name}/{fingerprint}/{job.Calls.Count}";
        if (withheld.TryGetValue(key, out var previous)) return previous;
        var reason = await CheckAction(job, id, name, args, ct);
        ct.ThrowIfCancellationRequested();
        if (attempt.Value != activeAttempt || pending || interrupt || state.Held || dirty)
            throw new OperationCanceledException(ct);
        if (reason != null)
        {
            // A withheld proposal never becomes a receipt or an uncertain in-flight action.
            return withheld[key] = $"Not executed: {reason} Use the available evidence. Do not repeat this proposal without new facts.";
        }
        var entry = new Invocation { TaskId = id, Tool = name, Fingerprint = fingerprint, RepeatSafe = safe, CheckNumber = job.CheckNumber };
        job.Calls.Add(entry);
        await Progress(job, $"Using {name} for {job.TaskById(id)?.Title}.");
        if (interrupt || pending || ct.IsCancellationRequested || attempt.Value != activeAttempt)
        {
            job.Calls.Remove(entry);
            await Save();
            throw new OperationCanceledException(ct);
        }
        entry.StartedAt = clock.GetUtcNow();
        var result = await execute();
        var value = JsonSerializer.SerializeToElement(result, Json);
        entry.Failed = value.ValueKind == JsonValueKind.Object &&
            (value.TryGetProperty("isError", out var error) && error.ValueKind == JsonValueKind.True ||
             value.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False) ||
            value.ValueKind == JsonValueKind.String && value.GetString()!.StartsWith("error:", StringComparison.OrdinalIgnoreCase);
        entry.Receipt = Limit(value.GetRawText(), 1800);
        // Keep the most recent successful polls. Never evict uncertain outcomes or mutation receipts.
        if (!entry.Failed && (safe || name == job.CheckTool))
        {
            var earlier = job.Calls.Where(c => c.Tool == name && c.Fingerprint == fingerprint &&
                c.Receipt != null && c.CheckNumber > 0 && c.CheckNumber < job.CheckNumber - 8).ToList();
            foreach (var old in earlier) job.Calls.Remove(old);
        }
        await Save();
        return result;
    }
}
