using Microsoft.AspNetCore.Authorization;

namespace Akryonix.BotIa.Api.Auth;

/// <summary>
/// Exige que la sesión pertenezca al negocio de la ruta y que la membresía persistida sea de un owner activo
/// (único rol que configura bots y catálogo hasta aprobar permisos detallados por empleado).
/// </summary>
public sealed class TenantOwnerRequirement : IAuthorizationRequirement
{
    public const string PolicyName = "TenantOwner";
    public const string AccountPolicyName = "Account";
}
