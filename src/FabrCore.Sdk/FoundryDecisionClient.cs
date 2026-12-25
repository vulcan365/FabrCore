using FabrCore.Core;
using Microsoft.Extensions.AI;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FabrCore.Sdk;

/// <summary>Calls a named deployment of Microsoft's Foundry Decision API.</summary>
public interface IFabrCoreDecisionClient
{
    /// <summary>Evaluate named noul, choice or score questions over a shared state and optional image assets.</summary>
    Task<JsonObject> DecideAsync(JsonNode state, JsonObject questions, JsonObject? assets = null,
        CancellationToken cancellationToken = default);
}

/// <param name="authorize">Adds the key or token to a request. It runs inside the call's total time.</param>
/// <param name="delay">Replaces the wait between tries in tests.</param>
internal sealed class FoundryDecisionClient(HttpClient http, Uri endpoint, ModelConfiguration model,
    Func<HttpRequestMessage, CancellationToken, ValueTask> authorize, TimeSpan timeout, bool emitAttributionHeaders,
    Func<TimeSpan, CancellationToken, Task>? delay = null) : IFabrCoreDecisionClient
{
    private const int MaxTries = 3;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public async Task<JsonObject> DecideAsync(JsonNode state, JsonObject questions, JsonObject? assets = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(questions);
        if (questions.Count == 0)
            throw new ArgumentException("Supply at least one named decision question.", nameof(questions));

        var payload = new Dictionary<string, object> { ["model"] = model.Model, ["state"] = state, ["questions"] = questions };
        if (assets is not null) payload["assets"] = assets;
        var body = JsonSerializer.Serialize(payload, JsonSerializerOptions.Web);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var started = Stopwatch.GetTimestamp();

        // A decision only reads, so repeating one is safe.
        for (var attempt = 1; ; attempt++)
        {
            var wait = TimeSpan.FromSeconds(0.5 * attempt + Random.Shared.NextDouble() * 0.25);
            try
            {
                using var response = await SendAsync(body, deadline.Token).ConfigureAwait(false);
                if (!IsTransient(response.StatusCode))
                    return await ReadAsync(response, deadline.Token).ConfigureAwait(false);

                wait = RetryAfter(response) ?? wait;
                if (!CanRetry(attempt, wait))
                    response.EnsureSuccessStatusCode();
            }
            catch (HttpRequestException ex) when (ex.StatusCode is null && CanRetry(attempt, wait))
            {
                // The connection was lost before an answer arrived.
            }

            await _delay(wait, deadline.Token).ConfigureAwait(false);
        }

        bool CanRetry(int attempt, TimeSpan wait) => attempt < MaxTries && Stopwatch.GetElapsedTime(started) + wait < timeout;
    }

    private async Task<HttpResponseMessage> SendAsync(string body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            // Not JsonContent: it streams without a Content-Length, which Foundry refuses.
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        await authorize(request, ct).ConfigureAwait(false);
        if (emitAttributionHeaders)
            AgentAttributionPipelinePolicy.ApplyHeaders((name, value) => request.Headers.Add(name, value));
        return await http.SendAsync(request, ct).ConfigureAwait(false);
    }

    private async Task<JsonObject> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (model.Authentication == ModelAuthentication.ManagedIdentity
            && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new HttpRequestException(
                ModelCredentialProvider.RefusedMessage(model.Name, (int)response.StatusCode), null, response.StatusCode);

        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false);
        return result?["answers"] is JsonObject ? result : throw new InvalidDataException("Foundry returned no decision answers.");
    }

    private static bool IsTransient(HttpStatusCode status) => (int)status is 408 or 429 or 500 or 502 or 503 or 504;

    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        var wait = header?.Delta ?? header?.Date - DateTimeOffset.UtcNow;
        return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
    }
}

/// <summary>
/// Sends decisions through <see cref="TokenTrackingChatClient"/>, so they count toward an agent's usage, budgets,
/// monitoring and evidence in the same way as chat.
/// </summary>
internal sealed class TrackedDecisionClient(IFabrCoreDecisionClient inner, Func<IChatClient, TokenTrackingChatClient> track)
    : IFabrCoreDecisionClient
{
    public async Task<JsonObject> DecideAsync(JsonNode state, JsonObject questions, JsonObject? assets = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(questions);

        // Image data stays out of the recorded prompt.
        var prompt = JsonSerializer.Serialize(new Dictionary<string, JsonNode> { ["state"] = state, ["questions"] = questions });
        using var client = track(new DecisionCall(ct => inner.DecideAsync(state, questions, assets, ct)));
        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, prompt)], null, cancellationToken)
            .ConfigureAwait(false);
        return (JsonObject)response.RawRepresentation!;
    }

    internal static UsageDetails? ReadUsage(JsonObject result)
    {
        if (result["usage"] is not JsonObject usage) return null;
        return new UsageDetails
        {
            InputTokenCount = Count(usage, "input_tokens") ?? Count(usage, "prompt_tokens"),
            OutputTokenCount = Count(usage, "output_tokens") ?? Count(usage, "completion_tokens"),
            TotalTokenCount = Count(usage, "total_tokens"),
            CachedInputTokenCount = Count(usage["input_tokens_details"] ?? usage["prompt_tokens_details"], "cached_tokens"),
            ReasoningTokenCount = Count(usage["output_tokens_details"] ?? usage["completion_tokens_details"], "reasoning_tokens")
        };
    }

    private static long? Count(JsonNode? usage, string name) =>
        usage is JsonObject counts && counts[name] is JsonValue value && value.TryGetValue(out long count) ? count : null;

    private sealed class DecisionCall(Func<CancellationToken, Task<JsonObject>> decide) : IChatClient
    {
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var result = await decide(cancellationToken).ConfigureAwait(false);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, result["answers"]!.ToJsonString()))
            {
                ModelId = result["model"] is JsonValue model && model.TryGetValue(out string? id) ? id : null,
                Usage = ReadUsage(result),
                RawRepresentation = result
            };
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
