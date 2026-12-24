namespace Akryonix.BotIa.Api.Contracts;

public sealed record ResetPasswordRequest(string? Token, string? Password)
{
    public override string ToString() => "ResetPasswordRequest { }";
}
