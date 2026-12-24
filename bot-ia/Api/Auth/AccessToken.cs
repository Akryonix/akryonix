namespace Akryonix.BotIa.Api.Auth;

/// <summary>Access JWT emitido y su instante de expiración.</summary>
public sealed record AccessToken(string Value, DateTimeOffset ExpiresAt)
{
    public override string ToString() => "[token oculto]";
}
