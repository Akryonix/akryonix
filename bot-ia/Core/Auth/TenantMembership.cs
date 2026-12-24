namespace Akryonix.BotIa.Core.Auth;

/// <summary>Membresía de una cuenta en un negocio; el rol y el estado son propios de cada negocio.</summary>
public sealed record TenantMembership
{
    private TenantMembership()
    {
    }

    /// <summary>Identificador de membresía (<c>users.id</c>), referenciado por las FKs compuestas existentes.</summary>
    public required Guid MembershipId { get; init; }

    public required Guid TenantId { get; init; }

    public required string TenantName { get; init; }

    public required bool TenantIsActive { get; init; }

    public required MembershipRole Role { get; init; }

    public required bool IsActive { get; init; }

    public static TenantMembership Create(
        Guid membershipId,
        Guid tenantId,
        string tenantName,
        bool tenantIsActive,
        MembershipRole role,
        bool isActive)
    {
        if (membershipId == Guid.Empty || tenantId == Guid.Empty)
        {
            throw new AuthValidationException("La membresía y el negocio son obligatorios.");
        }

        if (string.IsNullOrWhiteSpace(tenantName))
        {
            throw new AuthValidationException("El nombre del negocio es obligatorio.");
        }

        if (!Enum.IsDefined(role))
        {
            throw new AuthValidationException("El rol no es válido.");
        }

        return new TenantMembership
        {
            MembershipId = membershipId,
            TenantId = tenantId,
            TenantName = tenantName,
            TenantIsActive = tenantIsActive,
            Role = role,
            IsActive = isActive,
        };
    }
}
