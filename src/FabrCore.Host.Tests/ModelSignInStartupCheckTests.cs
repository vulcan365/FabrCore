using Azure.Core;
using FabrCore.Core;
using FabrCore.Host.Services;
using FabrCore.Sdk;
using Microsoft.Extensions.Logging.Abstractions;

namespace FabrCore.Host.Tests;

[TestClass]
public sealed class ModelSignInStartupCheckTests
{
    [TestMethod]
    public async Task HostWithOnlyKeys_StartsAsBefore()
    {
        var credential = new Credential();
        await Check(credential, Model("a", ModelAuthentication.ApiKey, "key"), Model("unused", ModelAuthentication.ApiKey, "")).StartAsync(default);
        Assert.AreEqual(0, credential.Requests);
    }

    [TestMethod]
    public async Task ManagedIdentity_IsProvedOncePerIdentity()
    {
        var credential = new Credential();
        await Check(credential, Model("a", ModelAuthentication.ManagedIdentity), Model("b", ModelAuthentication.ManagedIdentity)).StartAsync(default);
        Assert.AreEqual(1, credential.Requests);
    }

    [TestMethod]
    public async Task MissingIdentity_StopsTheHostAndSaysWhy()
    {
        var check = Check(new Credential { Fails = true }, Model("luna", ModelAuthentication.ManagedIdentity));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => check.StartAsync(default));
        StringAssert.Contains(error.Message, "Model 'luna' uses ManagedIdentity, but this host could not get a token");
        Assert.IsNotNull(error.InnerException);
    }

    [TestMethod]
    public async Task WrongManagedIdentitySettings_StopTheHost()
    {
        var check = Check(new Credential(), Model("luna", ModelAuthentication.ManagedIdentity, "key"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => check.StartAsync(default));
        StringAssert.Contains(error.Message, "Remove ApiKeyAlias");
    }

    private static ModelSignInStartupCheck Check(Credential credential, params ModelConfiguration[] models) => new(
        new Store(new FabrCoreConfiguration { ModelConfigurations = [.. models] }),
        NullLogger<ModelSignInStartupCheck>.Instance,
        new ModelCredentialProvider(_ => credential));

    private static ModelConfiguration Model(string name, ModelAuthentication authentication, string? alias = null) => new()
    {
        Name = name, Provider = "Azure", Uri = "https://foundry.test", Model = "x", Authentication = authentication, ApiKeyAlias = alias
    };

    private sealed class Store(FabrCoreConfiguration configuration) : IFabrCoreConfigurationStore
    {
        public bool SupportsWrites => false;
        public Task<FabrCoreConfiguration> GetConfigurationAsync(CancellationToken ct = default) => Task.FromResult(configuration);
        public Task SaveConfigurationAsync(FabrCoreConfiguration value, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Credential : TokenCredential
    {
        public bool Fails { get; init; }
        public int Requests { get; private set; }

        public override AccessToken GetToken(TokenRequestContext context, CancellationToken ct)
        {
            Requests++;
            return Fails ? throw new InvalidOperationException("no identity") : new AccessToken("token", DateTimeOffset.UtcNow.AddHours(1));
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken ct) => new(GetToken(context, ct));
    }
}
