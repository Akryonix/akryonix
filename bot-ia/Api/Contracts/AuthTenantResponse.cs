using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Api.Contracts;

/// <summary>Negocio elegible de la cuenta autenticada. El rol es informativo: nunca se acepta del cliente.</summary>
public sealed record AuthTenantResponse(Guid TenantId, string Name, string Role)
{
    public static AuthTenantResponse From(TenantMembership membership) =>
        new(membership.TenantId, membership.TenantName, MembershipRoles.ToStorage(membership.Role));
}
