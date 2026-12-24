namespace Akryonix.BotIa.Core.Auth;

/// <summary>Rol de una membresía en un negocio. <c>User</c> es el empleado.</summary>
public enum MembershipRole
{
    Owner,
    Admin,
    User,
}

/// <summary>Conversión entre <see cref="MembershipRole"/> y los valores de <c>users.role</c>.</summary>
public static class MembershipRoles
{
    public static string ToStorage(MembershipRole role) => role switch
    {
        MembershipRole.Owner => "owner",
        MembershipRole.Admin => "admin",
        MembershipRole.User => "user",
        _ => throw new AuthValidationException("El rol no es válido."),
    };

    public static MembershipRole FromStorage(string? value) => value switch
    {
        "owner" => MembershipRole.Owner,
        "admin" => MembershipRole.Admin,
        "user" => MembershipRole.User,
        _ => throw new AuthValidationException("El rol almacenado no es válido."),
    };

    /// <summary>Solo el propietario configura los bots del negocio.</summary>
    public static bool CanConfigureBots(MembershipRole role) => role == MembershipRole.Owner;
}
