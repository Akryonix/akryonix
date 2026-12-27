namespace Akryonix.BotIa.Core.Auth;

/// <summary>Claims de un ID token de Google ya verificado criptográficamente (firma, emisor, audiencia y vigencia).</summary>
public sealed record GoogleIdentityClaims(string Subject, EmailAddress Email, bool EmailVerified, string Nonce)
{
    public override string ToString() => "GoogleIdentityClaims { }";
}
