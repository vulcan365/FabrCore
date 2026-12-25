using System.Text.Json.Serialization;

namespace FabrCore.Core
{
    /// <summary>How FabrCore signs in to a model provider.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<ModelAuthentication>))]
    public enum ModelAuthentication
    {
        /// <summary>Send the API key named by <see cref="ModelConfiguration.ApiKeyAlias"/>.</summary>
        ApiKey,

        /// <summary>
        /// Send a Microsoft Entra token for the host's managed identity. Azure and FoundryDecision
        /// providers only.
        /// </summary>
        ManagedIdentity
    }
}
