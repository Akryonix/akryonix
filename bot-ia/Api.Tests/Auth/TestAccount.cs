namespace Akryonix.BotIa.Api.Tests.Auth;

/// <summary>Cuenta y membresía creadas por una prueba (se eliminan al liberar la fábrica).</summary>
public sealed record TestAccount(Guid AccountId, Guid MembershipId, Guid TenantId, string Email, string Password);
