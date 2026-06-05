namespace FabricSPN.Models;

/// <summary>
/// Response returned to the client for every /api/agent call.
/// Contains the Foundry agent answer plus evidence of tool execution.
/// </summary>
public sealed record AgentResponse
{
    public required string Status { get; init; }
    public required string CorrelationId { get; init; }
    public string? ConversationId { get; init; }
    public string? ResponseId { get; init; }
    public string? AssistantAnswer { get; init; }
    public List<ToolUsageSummary>? ToolEvidence { get; init; }
    public string? Error { get; init; }
}

public sealed class ToolUsageSummary
{
    public required string ItemId { get; init; }
    public required string Type { get; init; }
    public required string Status { get; init; }
    public string? Detail { get; init; }
}
