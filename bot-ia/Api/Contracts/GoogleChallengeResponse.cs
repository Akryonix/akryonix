using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Api.Contracts;

/// <summary>Desafío de un solo uso: el <c>nonce</c> se entrega a Google Identity Services y <c>challenge_id</c> vuelve al backend.</summary>
public sealed record GoogleChallengeResponse(string ChallengeId, string Nonce, int ExpiresIn)
{
    public static GoogleChallengeResponse From(GoogleChallenge challenge) =>
        new(challenge.ChallengeId, challenge.Nonce, (int)GoogleAuthService.ChallengeLifetime.TotalSeconds);

    public override string ToString() => "GoogleChallengeResponse { }";
}
