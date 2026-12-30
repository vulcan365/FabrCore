using Microsoft.Extensions.AI;
using System.Text.Json;
using FabrCore.Core;
using FabrCore.Sdk;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace FabrCore.Services;

internal sealed class MeasuredDecisionClient(IFabrCoreDecisionClient inner,
    Action<long, long?, long?, string?> record, Action? started = null, DecisionEvaluation? evaluation = null) : IFabrCoreDecisionClient
{
    public async Task<JsonObject> DecideAsync(JsonNode state, JsonObject questions, JsonObject? assets = null,
        CancellationToken cancellationToken = default)
    {
        started?.Invoke();
        var sw = Stopwatch.StartNew();
        try
        {
            var result = await inner.DecideAsync(state, questions, assets, cancellationToken);
            var usage = result["usage"] as JsonObject;
            var input = Count(usage?["input_tokens"] ?? usage?["prompt_tokens"]);
            var output = Count(usage?["output_tokens"] ?? usage?["completion_tokens"]);
            var scores = DecisionEvaluation.ReadScores(questions, result);
            var error = scores is null ? "InvalidDecisionAnswers" : null;
            evaluation?.Record(questions, sw.ElapsedMilliseconds, input, output, error, scores);
            record(sw.ElapsedMilliseconds, input, output, error);
            return result;
        }
        catch (Exception ex)
        {
            evaluation?.Record(questions, sw.ElapsedMilliseconds, null, null, ex.GetType().Name);
            record(sw.ElapsedMilliseconds, null, null, ex.GetType().Name);
            throw;
        }
    }

    private static long? Count(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<long>(out var count) ? count : null;
}

internal sealed record DecisionSample(string Task, int Questions, long Ms, long? InputTokens, long? OutputTokens, string? Error,
    int? UncertainRelevanceScores, double? DomainConfidence);

internal sealed record DecisionEvaluation(string Mode, string? Alias, string? Deployment)
{
    public ConcurrentQueue<DecisionSample> Calls { get; init; } = new();
    public bool Passed => Mode switch
    {
        "required" => !Calls.IsEmpty && Calls.All(c => c.Error is null),
        "off" => Calls.IsEmpty,
        _ => true
    };

    // Work on the per-run configuration parsed from disk. Never edit the model file.
    public static DecisionEvaluation Configure(FabrCoreConfiguration models, string mode)
    {
        if (mode is not ("off" or "auto" or "required"))
            throw new ArgumentException("--decisions must be off, auto or required.");
        var aliases = DecisionScoring.Aliases;
        var selected = aliases.Select(alias => models.ModelConfigurations.FirstOrDefault(m =>
            string.Equals(m.Name, alias, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(m.Provider, "FoundryDecision", StringComparison.OrdinalIgnoreCase))).FirstOrDefault(m => m != null);
        if (mode == "required" && selected is null)
            throw new ArgumentException("--decisions required needs a FoundryDecision alias named decisions or decision.");
        if (mode == "off")
        {
            models.ModelConfigurations.RemoveAll(m => aliases.Contains(m.Name, StringComparer.OrdinalIgnoreCase)
                && string.Equals(m.Provider, "FoundryDecision", StringComparison.OrdinalIgnoreCase));
            selected = null;
        }
        return new(mode, selected?.Name, selected?.Model);
    }

    internal void Record(JsonObject questions, long ms, long? input, long? output, string? error, Dictionary<string, double>? scores = null)
    {
        var task = questions.First().Key;
        if (task.StartsWith('m') && int.TryParse(task.AsSpan(1), out _))
            task = questions[task]?["instructions"]?.ToString().Contains("expired") == true ? "staleness" : "relevance";
        Calls.Enqueue(new(task, questions.Count, ms, input, output, error,
            task == "relevance" ? scores?.Values.Count(p => p is > DecisionScoring.Reject and < DecisionScoring.Accept) : null,
            task == "domain" ? scores?.GetValueOrDefault("domain") : null));
    }

    // Use exactly the production parser so malformed answers cannot satisfy coverage.
    internal static Dictionary<string, double>? ReadScores(JsonObject questions, JsonObject result)
    {
        var scores = new Dictionary<string, DecisionAnswer>();
        try
        {
            DecisionScoring.ReadAnswers(result, questions, scores);
            return scores.ToDictionary(p => p.Key, p => p.Value.Probability);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}

// MAI's chat endpoint rejects response_format. Only the eval selection schemas are
// adapted here. Preserve the original options for telemetry and validate labels locally.
internal sealed class PromptedSelectionClient(IChatClient inner) : DelegatingChatClient(inner)
{
    public static async Task<IChatClient> CreateAsync(IFabrCoreChatClientService service, string name, int timeout)
    {
        var client = await service.GetChatClient(name, timeout);
        if (service is FabrCoreChatClientService &&
            Uri.TryCreate((await service.GetModelConfigurationAsync(name)).Uri, UriKind.Absolute, out var uri) &&
            uri.AbsolutePath.TrimEnd('/').Equals("/mai/v1", StringComparison.OrdinalIgnoreCase))
            return new PromptedSelectionClient(client);
        return client;
    }

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (options?.ResponseFormat is not ChatResponseFormatJson
            { SchemaName: "memory_selection_v1" or "memory_selection_verification_v1", Schema: { } schema })
            return await base.GetResponseAsync(messages, options, cancellationToken);

        var prompt = new ChatMessage(ChatRole.System,
            "Return only one JSON object with a selected_memories array of exact string labels. No Markdown or explanation.");
        var request = options.Clone();
        request.ResponseFormat = null;
        var response = await base.GetResponseAsync(messages.Prepend(prompt), request, cancellationToken);
        var valid = schema.GetProperty("properties").GetProperty("selected_memories").GetProperty("items")
            .GetProperty("enum").EnumerateArray().Select(x => x.GetString()).ToHashSet(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(response.Text);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || doc.RootElement.EnumerateObject().Count() != 1 ||
            !doc.RootElement.TryGetProperty("selected_memories", out var ids) || ids.ValueKind != JsonValueKind.Array ||
            ids.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || !valid.Contains(x.GetString())))
            throw new InvalidDataException("Invalid prompted selection response.");
        return response;
    }
}
