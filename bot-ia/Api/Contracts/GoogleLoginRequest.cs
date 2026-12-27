namespace Akryonix.BotIa.Api.Contracts;

public sealed record GoogleLoginRequest(string? ChallengeId, string? IdToken)
{
    public override string ToString() => "GoogleLoginRequest { }";
}
