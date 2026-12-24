using Akryonix.BotIa.Api.Auth;

namespace Akryonix.BotIa.Api.Contracts;

/// <summary>Nuevo access token con alcance de negocio tras seleccionar un negocio.</summary>
public sealed record AuthSelectionResponse(string AccessToken, string TokenType, int ExpiresIn, AuthTenantResponse Tenant)
{
    public static AuthSelectionResponse From(AccessToken token, AuthTenantResponse tenant) =>
        new(token.Value, "Bearer", (int)AuthSettings.AccessTokenLifetime.TotalSeconds, tenant);

    public override string ToString() => "AuthSelectionResponse { }";
}
