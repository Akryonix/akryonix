namespace Akryonix.BotIa.Api.Contracts;

public sealed record GoogleLinkRequest(string? ChallengeId, string? IdToken, string? Password)
{
    public override string ToString() => "GoogleLinkRequest { }";
}
