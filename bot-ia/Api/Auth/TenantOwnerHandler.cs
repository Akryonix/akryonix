using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;
using Microsoft.AspNetCore.Authorization;

namespace Akryonix.BotIa.Api.Auth;

/// <summary>
/// Autoriza rutas <c>/api/tenants/{tenantId}/...</c>: el negocio de la ruta debe coincidir con el de la sesión
/// y el estado actual de cuenta, correo, negocio y membresía se relee de PostgreSQL. El rol nunca se toma del token.
/// </summary>
public sealed class TenantOwnerHandler(
    IHttpContextAccessor accessor,
    IAuthAccountRepository accounts) : AuthorizationHandler<TenantOwnerRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        TenantOwnerRequirement requirement)
    {
        var http = accessor.HttpContext;
        if (http is null
            || context.User.Identity?.IsAuthenticated != true
            || !Guid.TryParse(http.GetRouteValue("tenantId")?.ToString(), out var routeTenant)
            || http.Items[JwtBearerConfigurator.SessionItem] is not SessionState session
            || session.TenantId != routeTenant
            || session.MembershipId is null)
        {
            return;
        }

        MembershipAuthorization? current;
        try
        {
            current = await accounts.ResolveMembershipAsync(session.AccountId, routeTenant, http.RequestAborted);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            http.Items[JwtBearerConfigurator.UnavailableItem] = true;
            return;
        }

        if (MembershipAuthorization.Evaluate(current) == AuthorizationDecision.Allowed
            && current!.MembershipId == session.MembershipId
            && MembershipRoles.CanConfigureBots(current.Role))
        {
            context.Succeed(requirement);
        }
    }
}
