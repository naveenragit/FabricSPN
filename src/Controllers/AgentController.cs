using FabricSPN.Models;
using FabricSPN.Services;
using Microsoft.AspNetCore.Mvc;

namespace FabricSPN.Controllers;

/// <summary>
/// Main API controller. Accepts a question and calls the Foundry v2 Responses
/// API using the service-principal / managed-identity of THIS application.
///
/// Auth model:
///   - This endpoint is anonymous by default. If you need to gate it,
///     put API Management, an Easy Auth filter, or [Authorize] in front.
///   - The Foundry call uses the app's identity — not the caller's.
///     Therefore Fabric RLS based on end-user identity does NOT apply.
///     Either grant the SP/MI access to the data it should see, or enforce
///     row filtering yourself (e.g., pass repCode as a parameter).
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class AgentController : ControllerBase
{
    private readonly IFoundryAgentService _foundryAgentService;
    private readonly ILogger<AgentController> _logger;

    public AgentController(
        IFoundryAgentService foundryAgentService,
        ILogger<AgentController> logger)
    {
        _foundryAgentService = foundryAgentService;
        _logger = logger;
    }

    /// <summary>POST /api/agent — run the Foundry agent for a question.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(AgentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Post(
        [FromBody] AgentRequest request,
        CancellationToken cancellationToken)
    {
        var correlationId = Guid.NewGuid().ToString("N")[..12];

        _logger.LogInformation(
            "[{CorrelationId}] Request: Question='{Question}', ConversationId={ConversationId}",
            correlationId, Truncate(request.Question, 100), request.ConversationId);

        var agentResponse = await _foundryAgentService.RunAgentAsync(
            request.Question,
            request.ConversationId,
            correlationId,
            cancellationToken);

        _logger.LogInformation(
            "[{CorrelationId}] Response: Status={Status}, ConversationId={ConversationId}, ResponseId={ResponseId}",
            correlationId, agentResponse.Status, agentResponse.ConversationId, agentResponse.ResponseId);

        return Ok(agentResponse);
    }

    private static string Truncate(string value, int max)
        => value.Length <= max ? value : value[..max] + "…";
}
