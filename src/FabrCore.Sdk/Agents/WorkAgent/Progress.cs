using System.Text.Json;
using FabrCore.Core;

namespace FabrCore.Sdk.Agents;

public partial class FabrCoreWorkAgent
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static string Limit(string? value, int max = 4000) =>
        value is null ? "" : value.Length > max ? value[..max] : value;

    private static Objective? Select(WorkState copy, Input input)
    {
        var candidates = copy.Jobs.Where(j => j.Matches(input));
        if (!string.IsNullOrEmpty(input.Target)) return candidates.FirstOrDefault(j => j.Id == input.Target);
        return candidates.FirstOrDefault(j => j.Id == copy.Current)
            ?? candidates.FirstOrDefault(j => !j.Finished) ?? candidates.LastOrDefault();
    }

    private static IEnumerable<AgentMessage> Messages(Objective job, bool held, string text, bool include)
    {
        var items = job.Plan?.AllWork ?? [];
        var pages = include && items.Count > 0 ? items.Chunk(24).ToArray() : [Array.Empty<WorkItem>()];
        for (int i = 0; i < pages.Length; ++i)
        {
            var payload = new
            {
                schemaVersion = 1, objectiveId = job.Id, job.Revision, job.ListRevision,
                title = Limit(job.Goal, 300), status = held && !job.Finished ? "paused" : job.Status,
                held, job.Question, currentTaskId = job.Focus,
                nextCheckUtc = job.CheckAt, job.RepeatSeconds, job.CheckNumber, job.CheckReason,
                counts = new { total = items.Count, completed = items.Count(x => x.Status == "completed"),
                    blocked = items.Count(x => x.Status == "blocked") },
                tasksIncluded = include, part = i + 1, parts = pages.Length,
                tasks = include ? pages[i].Select(t => new { t.Id, title = Limit(t.Title, 240), t.Status,
                    t.Attempts, blockedReason = Limit(t.BlockedReason, 200) }) : null
            };
            yield return new AgentMessage
            {
                MessageType = SystemMessageTypes.Status, Channel = job.Channel, Message = text,
                DataType = "application/vnd.fabrcore.work-status+json",
                Data = JsonSerializer.SerializeToUtf8Bytes(payload, Json)
            };
        }
    }

    private async Task<AgentMessage> Snapshot(AgentMessage message, Input input)
    {
        var copy = published;
        var job = Select(copy, input);
        var result = message.Response();
        if (job == null)
        {
            result.Message = "No matching objective in this conversation.";
            return result;
        }
        var parts = Messages(job, copy.Held, Describe(job, copy.Held), true).ToArray();
        result.Message = parts[0].Message;
        result.MessageType = parts[0].MessageType;
        result.DataType = parts[0].DataType;
        result.Data = parts[0].Data;
        foreach (var part in parts.Skip(1)) await SendToUserAsync(part);
        return result;
    }

    private static string Describe(Objective job, bool held)
    {
        var tasks = job.Plan?.AllWork ?? [];
        return $"{(held && !job.Finished ? "Paused" : job.Status)}: {Limit(job.Goal, 140)} " +
            $"({tasks.Count(t => t.Status == "completed")}/{tasks.Count} tasks complete). {job.Question}".TrimEnd() +
            (job.CheckAt.HasValue ? $" Next check at {job.CheckAt:u}." : "");
    }

    private void Report(Objective job, string text, bool list = false)
    {
        job.Revision++;
        if (list) job.ListRevision++;
        SetStatusMessage(text);
        state.Outbox.AddRange(Messages(job, state.Held, text, list));
    }

    private void Chat(string? channel, string text) =>
        state.Outbox.Add(new AgentMessage { MessageType = "chat", Channel = channel, Message = text });

    private sealed class DeliveryException(Exception inner) : Exception("Pending WorkAgent delivery.", inner);

    private async Task Deliver()
    {
        if (state.Outbox.Count == 0) return;
        try
        {
            foreach (var message in state.Outbox)
                await SendToUserAsync(message);
        }
        catch (Exception ex) { throw new DeliveryException(ex); }
        state.Outbox.Clear();
        await Save();
    }

    private async Task Progress(Objective job, string text, bool list = false)
    {
        Report(job, text, list);
        await Save();
        await Deliver();
    }
}
