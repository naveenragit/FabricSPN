namespace FabricSPN.Services;

/// <summary>
/// Acquires bearer tokens for the Foundry Agents API using the application's
/// own identity (service principal or managed identity).
///
/// Unlike OBO, the downstream Fabric tool will see THIS APP — not the end
/// user — so any Fabric RLS keyed off user identity will not apply.
/// Authorization must be enforced upstream (e.g. by the caller of this API)
/// or via Fabric predicates that key off a value injected by this service.
/// </summary>
public interface IFoundryTokenProvider
{
    /// <summary>Returns a cached, valid access token for the Foundry Agents API.</summary>
    Task<string> GetTokenAsync(CancellationToken cancellationToken = default);
}
