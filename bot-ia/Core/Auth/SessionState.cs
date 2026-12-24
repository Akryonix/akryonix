namespace Akryonix.BotIa.Core.Auth;

/// <summary>Estado persistido y vigente de una sesión de autenticación de una cuenta global.</summary>
public sealed record SessionState(
    Guid SessionId,
    Guid AccountId,
    Guid? TenantId,
    Guid? MembershipId,
    int SelectionVersion)
{
    public bool HasTenant => TenantId is not null && MembershipId is not null;
}
