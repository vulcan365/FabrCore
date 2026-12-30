using FabrCore.Sdk;
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace FabrCore.Services;

internal sealed class MeasuredDecisionClient(IFabrCoreDecisionClient inner,
    Action<long, long?, long?, string?> record, Action? started = null) : IFabrCoreDecisionClient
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
            record(sw.ElapsedMilliseconds, Count(usage?["input_tokens"] ?? usage?["prompt_tokens"]),
                Count(usage?["output_tokens"] ?? usage?["completion_tokens"]), null);
            return result;
        }
        catch (Exception ex)
        {
            record(sw.ElapsedMilliseconds, null, null, ex.GetType().Name);
            throw;
        }
    }

    private static long? Count(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<long>(out var count) ? count : null;
}
