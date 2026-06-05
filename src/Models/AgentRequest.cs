namespace FabricSPN.Models;

/// <summary>Inbound request body from the client.</summary>
public sealed class AgentRequest
{
    /// <summary>The user's natural-language question, forwarded to the Foundry agent.</summary>
    public required string Question { get; init; }

    /// <summary>Optional conversation ID to continue a previous conversation.</summary>
    public string? ConversationId { get; init; }
}
