namespace FabrCore.Host.A2A.Protocol;

/// <summary>
/// Wire adapter for A2A 0.3, for clients that do not speak 1.0 yet, such as Microsoft Copilot Studio.
/// The execution and store DTOs already have the 0.3 shape, so only the names and the card differ.
/// </summary>
internal static class A2AV03
{
    /// <summary>What a 0.3 card says. The specification uses the full version there.</summary>
    public const string CardVersion = "0.3.0";

    /// <summary>A call without a version header is a 0.3 call, says the specification.</summary>
    public static bool Accepts(string header) => header is "" or A2AProtocol.Version03 or CardVersion;

    /// <summary>The 1.0 name of a 0.3 JSON-RPC method, or null when 0.3 has no such method.</summary>
    public static string? Method(string name) => name switch
    {
        "message/send" => A2AProtocol.MethodMessageSend,
        "message/stream" => A2AProtocol.MethodMessageStream,
        "tasks/get" => A2AProtocol.MethodTasksGet,
        "tasks/cancel" => A2AProtocol.MethodTasksCancel,
        "tasks/resubscribe" => A2AProtocol.MethodTasksResubscribe,
        "tasks/pushNotificationConfig/set" => A2AProtocol.MethodPushNotificationSet,
        "tasks/pushNotificationConfig/get" => A2AProtocol.MethodPushNotificationGet,
        "tasks/pushNotificationConfig/list" => A2AProtocol.MethodPushNotificationList,
        "tasks/pushNotificationConfig/delete" => A2AProtocol.MethodPushNotificationDelete,
        "agent/getAuthenticatedExtendedCard" => A2AProtocol.MethodAgentAuthenticatedExtendedCard,
        _ => null,
    };
}
