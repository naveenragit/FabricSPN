using FabricSPN.Models;
using FabricSPN.Services;
using Microsoft.Bot.Builder;
using Microsoft.Bot.Builder.Teams;
using Microsoft.Bot.Schema;

namespace FabricSPN.Bot;

/// <summary>
/// Teams bot that forwards every message to the Foundry agent using the
/// app's service-principal identity (NO user sign-in, NO OBO).
///
/// Flow:
///   1. User sends a message in Teams.
///   2. This bot calls IFoundryAgentService, which acquires an SPN bearer
///      token (https://ai.azure.com/.default) and POSTs to /openai/responses.
///   3. The Foundry agent's Fabric tool (configured for identity passthrough)
///      forwards that same SPN identity to the Fabric data agent.
///   4. The Fabric data agent treats the SPN like any other Entra identity
///      and runs queries scoped to what the SPN can see.
///
/// Prerequisites (per https://learn.microsoft.com/fabric/data-science/data-agent-service-principal):
///   - Tenant setting "Service principals can use Fabric APIs" enabled.
///   - SPN added to the Fabric workspace (Member/Contributor) hosting the data agent.
///   - SPN granted read access on every attached data source.
///   - SPN granted Azure AI User/Developer on the Foundry project.
///
/// Limitations from that doc:
///   - Managed identities are NOT supported by Fabric data agent — must be an SPN.
///   - KQL-backed data agents do not yet support SPN auth.
/// </summary>
public class FabricSpnBot : TeamsActivityHandler
{
    private readonly IFoundryAgentService _foundryService;
    private readonly ILogger<FabricSpnBot> _logger;

    public FabricSpnBot(
        IFoundryAgentService foundryService,
        ILogger<FabricSpnBot> logger)
    {
        _foundryService = foundryService;
        _logger = logger;
    }

    protected override async Task OnMessageActivityAsync(
        ITurnContext<IMessageActivity> turnContext,
        CancellationToken cancellationToken)
    {
        var correlationId = Guid.NewGuid().ToString("N")[..12];
        var question = turnContext.Activity.Text?.Trim();

        if (string.IsNullOrEmpty(question))
        {
            await turnContext.SendActivityAsync(
                "Please send me a question about your data.",
                cancellationToken: cancellationToken);
            return;
        }

        _logger.LogInformation(
            "[{CorrelationId}] Bot message from {From} on {Channel}, Question='{Question}'",
            correlationId,
            turnContext.Activity.From?.Name ?? "unknown",
            turnContext.Activity.ChannelId,
            Truncate(question, 100));

        // Typing indicator while the agent is running.
        await turnContext.SendActivityAsync(
            new Activity { Type = ActivityTypes.Typing },
            cancellationToken);

        try
        {
            var response = await _foundryService.RunAgentAsync(
                question,
                conversationId: null,
                correlationId,
                cancellationToken);

            await turnContext.SendActivityAsync(FormatResponse(response), cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[{CorrelationId}] Bot processing error", correlationId);
            await turnContext.SendActivityAsync(
                "Sorry, I hit an error processing that. Please try again.",
                cancellationToken: cancellationToken);
        }
    }

    protected override async Task OnMembersAddedAsync(
        IList<ChannelAccount> membersAdded,
        ITurnContext<IConversationUpdateActivity> turnContext,
        CancellationToken cancellationToken)
    {
        foreach (var member in membersAdded)
        {
            if (member.Id != turnContext.Activity.Recipient.Id)
            {
                await turnContext.SendActivityAsync(
                    "Hi! I'm the Fabric data assistant. Ask me a question about your data " +
                    "and I'll query it through the Foundry agent.",
                    cancellationToken: cancellationToken);
            }
        }
    }

    private static IActivity FormatResponse(AgentResponse response)
    {
        if (response.Status != "completed" || string.IsNullOrEmpty(response.AssistantAnswer))
        {
            return MessageFactory.Text(
                response.Error ?? "I couldn't get an answer. Please try rephrasing your question.");
        }
        return MessageFactory.Text(response.AssistantAnswer);
    }

    private static string Truncate(string value, int max)
        => value.Length <= max ? value : value[..max] + "…";
}
