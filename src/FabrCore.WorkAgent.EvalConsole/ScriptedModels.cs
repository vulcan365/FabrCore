using FabrCore.Core;
using FabrCore.Sdk;
using Microsoft.Extensions.AI;
using System.Text.Json.Nodes;

namespace FabrCore.WorkAgent.EvalConsole;

internal sealed class ScriptedModels(Script script, bool planner, bool decisions)
    : IFabrCoreChatClientService, IFabrCoreDecisionClient
{
    public Task<IChatClient> GetChatClient(string name, int networkTimeoutSeconds = 100) =>
        name == "default" || name == "taskworking" && planner
            ? Task.FromResult<IChatClient>(script) : throw new KeyNotFoundException(name);

    public Task<ModelConfiguration> GetModelConfigurationAsync(string name) => Task.FromResult(new ModelConfiguration
        { Name=name, Provider="Test", Uri="https://example.invalid", Model=name, ApiKeyAlias="", ContextWindowTokens=16384 });

    public Task<IFabrCoreDecisionClient> GetDecisionClient(string name) => decisions && name == "decision"
        ? Task.FromResult<IFabrCoreDecisionClient>(this) : throw new KeyNotFoundException(name);

    public Task<JsonObject> DecideAsync(JsonNode state, JsonObject questions, JsonObject? assets = null,
        CancellationToken cancellationToken = default) => Task.FromResult(new JsonObject
        { ["answers"] = new JsonObject { ["verified"] = new JsonObject { ["noul"] = 0.9 } } });

    public Task<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingsClient(string name) => throw new NotSupportedException();
#pragma warning disable MEAI001
    public Task<ISpeechToTextClient> GetAudioClient(string name, int networkTimeoutSeconds = 100) => throw new NotSupportedException();
#pragma warning restore MEAI001
}
