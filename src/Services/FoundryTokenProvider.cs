using Azure.Core;
using Azure.Identity;

namespace FabricSPN.Services;

/// <summary>
/// Token provider backed by <see cref="DefaultAzureCredential"/>.
///
/// Credential resolution order (handled by Azure.Identity):
///   1. EnvironmentCredential       — AZURE_TENANT_ID / AZURE_CLIENT_ID / AZURE_CLIENT_SECRET
///   2. WorkloadIdentityCredential  — federated workload identity (AKS, GitHub Actions, etc.)
///   3. ManagedIdentityCredential   — App Service / Container Apps / VM system or user MI
///   4. VisualStudioCredential, AzureCliCredential, AzurePowerShellCredential — local dev
///
/// This means the same code runs locally (via `az login`) and in Azure
/// (via Managed Identity) without changes.
///
/// Docs: https://learn.microsoft.com/dotnet/api/azure.identity.defaultazurecredential
/// </summary>
public sealed class FoundryTokenProvider : IFoundryTokenProvider
{
    /// <summary>
    /// Scope for the v2 Foundry Agents Responses API.
    /// "https://ai.azure.com/.default" returns all consented permissions
    /// for the Azure AI service the SP/MI has been granted access to.
    /// </summary>
    private static readonly string[] FoundryScopes = ["https://ai.azure.com/.default"];

    private readonly TokenCredential _credential;
    private readonly ILogger<FoundryTokenProvider> _logger;

    public FoundryTokenProvider(ILogger<FoundryTokenProvider> logger)
    {
        _logger = logger;

        // ExcludeInteractiveBrowserCredential keeps the chain non-interactive,
        // which is what we want for an unattended API.
        _credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions
        {
            ExcludeInteractiveBrowserCredential = true
        });
    }

    public async Task<string> GetTokenAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var token = await _credential.GetTokenAsync(
                new TokenRequestContext(FoundryScopes),
                cancellationToken);

            _logger.LogDebug("Acquired Foundry token (expires {Expiry})", token.ExpiresOn);
            return token.Token;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Failed to acquire Foundry token. Verify the service principal / managed " +
                "identity has been granted access to the Foundry project " +
                "(role: Azure AI Developer or higher).");
            throw new InvalidOperationException(
                $"Service principal token acquisition failed: {ex.Message}", ex);
        }
    }
}
