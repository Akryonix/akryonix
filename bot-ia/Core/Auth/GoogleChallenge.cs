namespace Akryonix.BotIa.Core.Auth;

/// <summary>Desafío entregado al cliente: identificador opaco y nonce. Solo sus hashes se persisten.</summary>
public sealed record GoogleChallenge(string ChallengeId, string Nonce, DateTimeOffset ExpiresAt)
{
    public override string ToString() => "GoogleChallenge { }";
}
