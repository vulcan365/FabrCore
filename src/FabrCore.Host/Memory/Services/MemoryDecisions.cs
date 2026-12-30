using FabrCore.Sdk;
using FabrCore.Services.Memory.Models;
using Microsoft.Extensions.Logging;
using System.Text.Json.Nodes;

namespace FabrCore.Services.Memory.Services;

internal static class MemoryDecisions
{
    // A normal semantic shortlist fits in one call. Preserve the original labels across
    // batches for long header scans, without ever sending actual memory IDs.
    internal static Task<Dictionary<string, DecisionAnswer>?> ScoreAsync(
        IFabrCoreChatClientService? clients, ILogger logger, List<MemoryHeader> candidates,
        object context, Func<string, string> question, CancellationToken ct) =>
        DecisionScoring.TryBatchesAsync(clients, logger, _ => Task.FromResult(
            Enumerable.Range(0, candidates.Count).Chunk(64).Select(indices =>
            {
                var questions = new JsonObject();
                var memories = new Dictionary<string, string>();
                foreach (var i in indices)
                {
                    var h = candidates[i];
                    var label = $"m{i}";
                    memories[label] = $"[{h.Type}{(h.IsPointInTime ? ", snapshot" : "")}] {h.UpdatedAt:yyyy-MM-dd} {h.Title}: {h.Description}";
                    questions[label] = DecisionScoring.Binary(question(label));
                }
                return new DecisionRequest(new { context, memories }, questions);
            })), ct);
}
