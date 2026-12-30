using FabrCore.Services.Memory.Abstractions;
using FabrCore.Services.Memory.Models;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace FabrCore.Services.Memory.Services;

/// <summary>Per-invocation, bounded SQL memory recall for Agent Framework and FabrCore harnesses.</summary>
public sealed class AgentMemoryContextProvider : AIContextProvider
{
    private readonly Func<string, CancellationToken, Task<MemoryRecallResult>> recallAsync;
    private readonly Func<MemoryRecallResult, string> format;
    private readonly int maxCharacters;

    public AgentMemoryContextProvider(IAgentMemoryService memory, int maxCharacters = 12000)
    {
        ArgumentNullException.ThrowIfNull(memory);
        recallAsync = (query, ct) => memory.RecallAsync(query, ct: ct);
        format = memory.FormatRecallContext;
        if (maxCharacters < 512) throw new ArgumentOutOfRangeException(nameof(maxCharacters));
        this.maxCharacters = maxCharacters;
    }

    internal AgentMemoryContextProvider(Func<string, CancellationToken, Task<MemoryRecallResult>> recallAsync,
        Func<MemoryRecallResult, string> format, int maxCharacters)
    {
        if (maxCharacters < 512) throw new ArgumentOutOfRangeException(nameof(maxCharacters));
        this.recallAsync = recallAsync;
        this.format = format;
        this.maxCharacters = maxCharacters;
    }

    protected override async ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        var query = context.AIContext.Messages?.LastOrDefault(m => m.Role == ChatRole.User && m.AuthorName is not ("agent-memory" or "agent-graphrag"))?.Text;
        if (string.IsNullOrWhiteSpace(query)) return new AIContext();
        var recall = await recallAsync(query, cancellationToken);
        // An index-only plan deliberately skips selection. For other plans, keep unrelated
        // pointers out of the prompt, including when the selector explicitly abstained.
        var indexOnly = recall.Plan?.Steps is [] or [RetrievalStep.HotIndexOnly];
        var text = format(indexOnly ? recall : new MemoryRecallResult
        {
            Plan = recall.Plan, WarmMemories = recall.WarmMemories, ArchiveResults = recall.ArchiveResults,
            SummaryNodes = recall.SummaryNodes, FreshnessWarnings = recall.FreshnessWarnings
        });
        if (string.IsNullOrEmpty(text)) return new AIContext();
        const string suffix = "\n[Memory context truncated; use recall/search tools for more.]\n</memory-context>";
        if (text.Length > maxCharacters) text = text[..(maxCharacters - suffix.Length)] + suffix;
        return new AIContext { Messages = [new ChatMessage(ChatRole.User, text) { AuthorName = "agent-memory" }] };
    }
}
