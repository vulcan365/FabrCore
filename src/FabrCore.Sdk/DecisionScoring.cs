using FabrCore.Core;
using FabrCore.Core.Monitoring;
using Microsoft.Extensions.Logging;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FabrCore.Sdk;

// The in-process host can check both aliases in one configuration snapshot, without
// fetching credentials or reporting a missing optional model as a configuration error.
internal interface IDecisionModelResolver
{
    Task<ModelConfiguration?> FindDecisionModelAsync(CancellationToken ct);
}

internal sealed record DecisionRequest(object State, JsonObject Questions);
internal sealed record DecisionAnswer(double Probability, string? Choice = null);

internal static class DecisionScoring
{
    internal static readonly string[] Aliases = ["decisions", "decision"];
    internal const double Accept = .80, Reject = .20;

    internal static JsonObject Binary(string instructions) =>
        new() { ["type"] = "noul", ["instructions"] = instructions };

    internal static JsonObject Choice(string instructions, JsonObject options) =>
        new() { ["type"] = "choice", ["instructions"] = instructions, ["criteria"] = options };

    internal static bool IsUnavailable(Exception ex) => ex is KeyNotFoundException or NotSupportedException
        or InvalidOperationException or HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound };

    private static async Task<IFabrCoreDecisionClient?> FindAsync(IFabrCoreChatClientService clients, CancellationToken ct)
    {
        if (clients is FabrCoreChatClientService service)
            return await service.FindDecisionClientAsync(ct);

        foreach (var alias in Aliases)
        {
            try
            {
                var client = await clients.GetDecisionClient(alias);
                if (client is not null) return client;
            }
            catch (Exception ex) when (IsUnavailable(ex)) { }
        }
        return null;
    }

    // Build state lazily. A partial or malformed batch must never masquerade as a negative answer.
    internal static Task<Dictionary<string, DecisionAnswer>?> TryAsync(
        IFabrCoreChatClientService? clients, ILogger logger, Func<DecisionRequest> build, CancellationToken ct,
        IAgentMessageMonitor? monitor = null, Action<JsonObject>? observe = null) =>
        TryBatchesAsync(clients, logger, _ => Task.FromResult<IEnumerable<DecisionRequest>>([build()]), ct, monitor, observe);

    internal static async Task<Dictionary<string, DecisionAnswer>?> TryBatchesAsync(
        IFabrCoreChatClientService? clients, ILogger logger, Func<CancellationToken, Task<IEnumerable<DecisionRequest>>> build,
        CancellationToken ct, IAgentMessageMonitor? monitor = null, Action<JsonObject>? observe = null)
    {
        ct.ThrowIfCancellationRequested();
        if (clients is null) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var client = await FindAsync(clients, deadline.Token).WaitAsync(deadline.Token);
            if (client is null) return null;
            List<(JsonNode State, JsonObject Questions)> batches = [];
            foreach (var (data, questions) in await build(deadline.Token))
            {
                if (questions.Count == 0 || batches.Count >= 4) return null;
                var state = JsonSerializer.SerializeToNode(data, JsonSerializerOptions.Web)!;
                // Stay below Decision-1.1's 32K context, reserving room for provider formatting.
                // Never silently truncate evidence used to skip a generative call.
                if (Encoding.UTF8.GetByteCount(state.ToJsonString()) +
                    Encoding.UTF8.GetByteCount(questions.ToJsonString()) > 28_000) return null;
                batches.Add((state, questions));
            }
            if (batches.Count == 0) return null;

            if (monitor is not null || LlmUsageScope.Current is not null || ChatRunSafetyScope.Current is not null)
                client = new TrackedDecisionClient(client, call =>
                    new TokenTrackingChatClient(call, LlmUsageScope.Current?.AgentHandle, monitor, logger: logger));

            // Independent batches share a deadline. Only use scores if every batch validates.
            var results = await Task.WhenAll(batches.Select(batch => client.DecideAsync(
                batch.State, batch.Questions, cancellationToken: deadline.Token))).WaitAsync(deadline.Token);
            ct.ThrowIfCancellationRequested();
            var scores = new Dictionary<string, DecisionAnswer>();
            for (var i = 0; i < results.Length; i++)
            {
                observe?.Invoke(results[i]);
                ReadAnswers(results[i], batches[i].Questions, scores);
            }
            return scores;
        }
        catch (Exception ex) when (ex is not FabrCoreRunStoppedException)
        {
            ct.ThrowIfCancellationRequested();
            logger.LogDebug("Optional decision unavailable ({Failure}), using normal path", ex.GetType().Name);
            return null;
        }
    }

    internal static void ReadAnswers(JsonObject result, JsonObject questions, Dictionary<string, DecisionAnswer> scores)
    {
        if (result["answers"] is not JsonObject answers || answers.Count != questions.Count)
            throw new InvalidDataException();

        foreach (var (name, question) in questions)
        {
            if (answers[name] is not JsonObject answer) throw new InvalidDataException();
            if (question!["criteria"] is JsonObject options)
            {
                var label = answer["choice"]?.GetValue<string>();
                if (label is null || !options.ContainsKey(label) || answer["probabilities"] is not JsonObject probabilities
                    || probabilities.Count != options.Count) throw new InvalidDataException();
                var sum = options.Sum(option => Probability(probabilities[option.Key]));
                if (Math.Abs(sum - 1) > .01) throw new InvalidDataException();
                scores[name] = new(Probability(probabilities[label]), label);
            }
            else scores[name] = new(Probability(answer["noul"]));
        }
    }

    private static double Probability(JsonNode? value)
    {
        if (value is JsonValue number && number.TryGetValue<double>(out var p) && p is >= 0 and <= 1) return p;
        throw new InvalidDataException();
    }
}
