namespace Akryonix.BotIa.Core.Auth;

public sealed record LoginResult(LoginOutcome Outcome, AuthenticatedSession? Session);
