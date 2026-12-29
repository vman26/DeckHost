namespace DeckHost.App.Assistant;

/// <summary>What the user reads when a service doesn't answer as it should; the same words for every service.</summary>
internal static class AiProblems
{
    public static string WrongKey(string service) => $"{service} doesn't accept this API key. Check it under Connection.";

    public static string WrongModel(string service) => $"This API key can't use this model of {service}. Pick another one under Connection.";

    public static string Limit(string service) => $"Your {service} account reached a limit or has no credit. Wait a moment, or check it on the service's website.";

    public static string Busy(string service) => $"{service} is busy or has a problem right now. Try again in a minute.";

    public static string Refused(string service, string reason) => $"{service} couldn't take the request: {Short(reason)}";

    public static string Unreachable(string service) => $"DeckHost can't reach {service}. Check your internet connection.";

    public static string TooSlow(string service) => $"{service} took too long to answer. Try again.";

    public static string Unreadable(string service) => $"The answer of {service} broke off or couldn't be read. Try again.";

    public static string Short(string message)
    {
        const int most = 300;
        return message.Length <= most ? message : message[..most] + "…";
    }
}
