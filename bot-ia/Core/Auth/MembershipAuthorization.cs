namespace Akryonix.BotIa.Core.Auth;

/// <summary>Resultado de evaluar si una cuenta puede operar en un negocio. Cualquier duda deniega.</summary>
public enum AuthorizationDecision
{
    Allowed,
    NoMembership,
    AccountDisabled,
    EmailNotVerified,
    TenantSuspended,
    MembershipInactive,
}

/// <summary>Estado persistido de cuenta + negocio + membresía, del que se deriva la decisión de acceso.</summary>
public sealed record MembershipAuthorization
{
    private MembershipAuthorization()
    {
    }

    public required Guid AccountId { get; init; }

    public required Guid TenantId { get; init; }

    public required Guid MembershipId { get; init; }

    public required MembershipRole Role { get; init; }

    public required AccountStatus AccountStatus { get; init; }

    public required bool EmailVerified { get; init; }

    public required bool TenantIsActive { get; init; }

    public required bool MembershipActive { get; init; }

    /// <summary>Decisión con orden fijo: cuenta, correo, negocio y membresía.</summary>
    public AuthorizationDecision Decision =>
        AccountStatus != AccountStatus.Active ? AuthorizationDecision.AccountDisabled
        : !EmailVerified ? AuthorizationDecision.EmailNotVerified
        : !TenantIsActive ? AuthorizationDecision.TenantSuspended
        : !MembershipActive ? AuthorizationDecision.MembershipInactive
        : AuthorizationDecision.Allowed;

    public bool IsAllowed => Decision == AuthorizationDecision.Allowed;

    /// <summary>Decisión ante un estado ausente (sin membresía): siempre deniega.</summary>
    public static AuthorizationDecision Evaluate(MembershipAuthorization? state) =>
        state?.Decision ?? AuthorizationDecision.NoMembership;

    public static MembershipAuthorization Create(
        Guid accountId,
        Guid tenantId,
        Guid membershipId,
        MembershipRole role,
        AccountStatus accountStatus,
        bool emailVerified,
        bool tenantIsActive,
        bool membershipActive)
    {
        if (accountId == Guid.Empty || tenantId == Guid.Empty || membershipId == Guid.Empty)
        {
            throw new AuthValidationException("La cuenta, el negocio y la membresía son obligatorios.");
        }

        if (!Enum.IsDefined(role) || !Enum.IsDefined(accountStatus))
        {
            throw new AuthValidationException("El rol o el estado de la cuenta no es válido.");
        }

        return new MembershipAuthorization
        {
            AccountId = accountId,
            TenantId = tenantId,
            MembershipId = membershipId,
            Role = role,
            AccountStatus = accountStatus,
            EmailVerified = emailVerified,
            TenantIsActive = tenantIsActive,
            MembershipActive = membershipActive,
        };
    }
}
