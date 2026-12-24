namespace Akryonix.BotIa.Api.Contracts;

public sealed record RefreshRequest(string? RefreshToken)
{
    public override string ToString() => "RefreshRequest { }";
}
