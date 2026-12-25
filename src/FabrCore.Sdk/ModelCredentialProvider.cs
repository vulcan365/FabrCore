using Azure.Core;
using Azure.Identity;
using FabrCore.Core;
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections.Concurrent;

namespace FabrCore.Sdk;

/// <summary>
/// Holds one credential per identity for the life of the process, so tokens are kept and renewed in one place.
/// </summary>
internal sealed class ModelCredentialProvider(Func<string?, TokenCredential> create)
{
    /// <summary>The token scope for Azure OpenAI and Foundry models.</summary>
    public const string Scope = "https://cognitiveservices.azure.com/.default";

    private readonly ConcurrentDictionary<string, Lazy<TokenCredential>> _credentials = new(StringComparer.OrdinalIgnoreCase);

    public static ModelCredentialProvider Shared { get; } = new(clientId =>
        UsesDeveloperSignIn(Environment.GetEnvironmentVariable)
            ? new CachedTokenCredential(new ChainedTokenCredential(
                new AzureCliCredential(), new VisualStudioCredential(), new AzureDeveloperCliCredential()))
            : new ManagedIdentityCredential(
                (clientId ?? NullIfBlank(Environment.GetEnvironmentVariable("AZURE_CLIENT_ID"))) is { } id
                    ? ManagedIdentityId.FromUserAssignedClientId(id)
                    : ManagedIdentityId.SystemAssigned));

    /// <param name="clientId">The user-assigned identity, or null for the host's only identity.</param>
    public TokenCredential Get(string? clientId)
    {
        clientId = NullIfBlank(clientId);
        return _credentials.GetOrAdd(clientId ?? "", _ => new Lazy<TokenCredential>(() => create(clientId))).Value;
    }

    /// <summary>
    /// A Development process that Azure gave no identity uses the developer's own sign-in. Everything else must
    /// have a managed identity: a missing one is reported, never replaced by another credential.
    /// </summary>
    internal static bool UsesDeveloperSignIn(Func<string, string?> environment) =>
        string.IsNullOrEmpty(environment("IDENTITY_ENDPOINT"))
        && string.IsNullOrEmpty(environment("MSI_ENDPOINT"))
        && string.Equals(environment("ASPNETCORE_ENVIRONMENT") ?? environment("DOTNET_ENVIRONMENT"),
            "Development", StringComparison.OrdinalIgnoreCase);

    internal static string RefusedMessage(string modelName, int status) =>
        $"Model '{modelName}' refused this host's Azure identity ({status}). Give the identity the " +
        "'Cognitive Services User' role on the Azure AI resource, and check that the resource's network rules allow this host.";

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Developer credentials start a process for every token, so keep each token until shortly before it expires.</summary>
    internal sealed class CachedTokenCredential(TokenCredential inner) : TokenCredential
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly Dictionary<string, AccessToken> _tokens = [];

        public override AccessToken GetToken(TokenRequestContext context, CancellationToken ct) =>
            GetTokenAsync(context, ct).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken ct)
        {
            // A claims challenge means the kept token was refused.
            var key = $"{context.TenantId}|{string.Join(' ', context.Scopes)}";
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (context.Claims is null && _tokens.TryGetValue(key, out var kept)
                    && kept.ExpiresOn > DateTimeOffset.UtcNow.AddMinutes(5))
                    return kept;
                return _tokens[key] = await inner.GetTokenAsync(context, ct).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}

/// <summary>Replaces a provider's bare 401 or 403 with an error that names the model and the missing role.</summary>
internal sealed class ManagedIdentityRefusalPolicy(string modelName) : PipelinePolicy
{
    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        ProcessNext(message, pipeline, currentIndex);
        ThrowIfRefused(message);
    }

    public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        await ProcessNextAsync(message, pipeline, currentIndex).ConfigureAwait(false);
        ThrowIfRefused(message);
    }

    private void ThrowIfRefused(PipelineMessage message)
    {
        if (message.Response is { Status: 401 or 403 } response)
            throw new ClientResultException(ModelCredentialProvider.RefusedMessage(modelName, response.Status), response);
    }
}
