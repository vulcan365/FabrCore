using Azure.Core;
using FabrCore.Core;
using FabrCore.Sdk;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FabrCore.Host.Services;

/// <summary>
/// Stops the host when a model needs a managed identity that is misconfigured or missing. Hosts that use only keys
/// start as they always have: a key model with no alias is logged here and fails when it is used.
/// </summary>
internal sealed class ModelSignInStartupCheck(
    IFabrCoreConfigurationStore configurationStore,
    ILogger<ModelSignInStartupCheck> logger,
    ModelCredentialProvider? credentials = null) : IHostedService
{
    private static readonly TimeSpan TokenTimeout = TimeSpan.FromSeconds(30);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Reading a missing local file creates it, which a host without models should not have to allow.
        if (configurationStore is LocalFileConfigurationStore { FileExists: false })
            return;

        FabrCoreConfiguration configuration;
        try
        {
            configuration = await configurationStore.GetConfigurationAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Model sign-in settings could not be checked at startup.");
            return;
        }

        var problems = new List<string>();
        foreach (var model in configuration.ModelConfigurations)
        {
            if (ModelConfigurationValidator.FindSignInProblem(model) is not { } problem)
                continue;
            if (model.Authentication == ModelAuthentication.ApiKey)
                logger.LogWarning("{Problem} Calls to this model will fail.", problem);
            else
                problems.Add(problem);
        }

        if (problems.Count > 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, problems));

        await Task.WhenAll(configuration.ModelConfigurations
            .Where(model => model.Authentication == ModelAuthentication.ManagedIdentity)
            .GroupBy(model => model.ManagedIdentityClientId?.Trim() ?? "", StringComparer.OrdinalIgnoreCase)
            .Select(models => CheckIdentityAsync(models.Key, models.Select(model => model.Name), cancellationToken)));
    }

    private async Task CheckIdentityAsync(string clientId, IEnumerable<string> modelNames, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TokenTimeout);
        try
        {
            await (credentials ?? ModelCredentialProvider.Shared).Get(clientId)
                .GetTokenAsync(new TokenRequestContext([ModelCredentialProvider.Scope]), deadline.Token);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException(
                $"Model '{string.Join("', '", modelNames)}' uses ManagedIdentity, but this host could not get a token for " +
                (clientId.Length > 0 ? $"identity '{clientId}'" : "its identity") +
                ". Assign the identity to the host, and set ManagedIdentityClientId when it is user-assigned. " +
                "On a developer PC, set ASPNETCORE_ENVIRONMENT to Development and sign in with 'az login'.", ex);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
