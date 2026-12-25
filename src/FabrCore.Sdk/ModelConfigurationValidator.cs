using FabrCore.Core;

namespace FabrCore.Sdk;

/// <summary>Checks that a model's sign-in settings fit together, and names the model and field that are wrong.</summary>
internal static class ModelConfigurationValidator
{
    /// <summary>Returns what is wrong with the model's sign-in settings, or null.</summary>
    public static string? FindSignInProblem(ModelConfiguration model)
    {
        if (model.Authentication == ModelAuthentication.ApiKey)
            return string.IsNullOrWhiteSpace(model.ApiKeyAlias)
                ? $"Model '{model.Name}' uses ApiKey but has no ApiKeyAlias."
                : null;

        if (model.Authentication != ModelAuthentication.ManagedIdentity)
            return $"Model '{model.Name}' has unsupported Authentication '{model.Authentication}'. " +
                   "Supported values are: ApiKey, ManagedIdentity.";
        if (!model.Provider.Equals("Azure", StringComparison.OrdinalIgnoreCase)
            && !model.Provider.Equals("FoundryDecision", StringComparison.OrdinalIgnoreCase))
            return $"Model '{model.Name}': Provider '{model.Provider}' can't use ManagedIdentity. Use Azure or FoundryDecision.";
        if (!string.IsNullOrWhiteSpace(model.ApiKeyAlias))
            return $"Model '{model.Name}' uses ManagedIdentity and has an ApiKeyAlias. Remove ApiKeyAlias, or choose ApiKey.";
        if (!Uri.TryCreate(model.Uri, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return $"Model '{model.Name}' uses ManagedIdentity, so its Uri must be an https address.";
        return null;
    }

    public static void ValidateSignIn(ModelConfiguration model)
    {
        if (FindSignInProblem(model) is { } problem)
            throw new InvalidOperationException(problem);
    }
}
