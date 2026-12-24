using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Api.Contracts;

public sealed record AuthAccountResponse(Guid Id, string Email, bool EmailVerified)
{
    public static AuthAccountResponse From(AuthAccount account) =>
        new(account.Id, account.Email.Value, account.IsEmailVerified);
}
