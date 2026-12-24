using Akryonix.BotIa.Api.Auth;
using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Api.Contracts;

/// <summary>
/// Sesión emitida por login o refresh. Contiene tokens: se entrega solo a quien se autentica y con
/// <c>Cache-Control: no-store</c>.
/// </summary>
public sealed record AuthSessionResponse(
    string AccessToken,
    string TokenType,
    int ExpiresIn,
    string RefreshToken,
    DateTimeOffset RefreshExpiresAt,
    AuthAccountResponse Account,
    bool TenantSelectionRequired,
    AuthTenantResponse? Tenant,
    IReadOnlyList<AuthTenantResponse> Tenants)
{
    public static AuthSessionResponse From(AuthenticatedSession session, AccessToken accessToken)
    {
        var tenants = session.EligibleMemberships.Select(AuthTenantResponse.From).ToList();
        var selected = session.State.HasTenant
            ? session.EligibleMemberships.FirstOrDefault(m => m.TenantId == session.State.TenantId)
            : null;
        return new AuthSessionResponse(
            accessToken.Value,
            "Bearer",
            (int)AuthSettings.AccessTokenLifetime.TotalSeconds,
            session.RefreshToken,
            session.RefreshExpiresAt,
            AuthAccountResponse.From(session.Account),
            TenantSelectionRequired: selected is null && tenants.Count > 1,
            selected is null ? null : AuthTenantResponse.From(selected),
            tenants);
    }

    public override string ToString() => "AuthSessionResponse { }";
}
