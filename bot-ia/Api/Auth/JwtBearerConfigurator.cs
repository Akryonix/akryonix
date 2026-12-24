using System.Security.Claims;
using Akryonix.BotIa.Api.Contracts;
using Akryonix.BotIa.Core.Abstractions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Akryonix.BotIa.Api.Auth;

/// <summary>
/// Configura el handler oficial JwtBearer: firma, algoritmo permitido, emisor, audiencia, expiración y claims
/// obligatorios; además contrasta cada token con la sesión persistida (revocación, expiración, cuenta y
/// selección vigente de negocio). La clave se resuelve en cada validación; sin clave, ningún token es válido.
/// </summary>
public sealed class JwtBearerConfigurator(AuthSettings settings) : IConfigureNamedOptions<JwtBearerOptions>
{
    public const string SessionItem = "auth.session";
    public const string UnavailableItem = "auth.unavailable";

    public void Configure(JwtBearerOptions options) => Configure(JwtBearerDefaults.AuthenticationScheme, options);

    public void Configure(string? name, JwtBearerOptions options)
    {
        if (name != JwtBearerDefaults.AuthenticationScheme)
        {
            return;
        }

        options.MapInboundClaims = false;
        options.SaveToken = false;
        options.RequireHttpsMetadata = false; // No hay metadatos remotos: la clave es simétrica y local.
        options.TokenValidationParameters = new TokenValidationParameters
        {
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            ValidIssuer = settings.Issuer,
            ValidAudience = settings.Audience,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            NameClaimType = "sub",
            IssuerSigningKeyResolver = (_, _, _, _) =>
                settings.SigningKey is { } key ? [new SymmetricSecurityKey(key)] : [],
        };

        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = ValidateSessionAsync,
            OnChallenge = WriteChallengeAsync,
            OnForbidden = WriteForbiddenAsync,
        };
    }

    private static async Task ValidateSessionAsync(TokenValidatedContext context)
    {
        var principal = context.Principal;
        if (!Guid.TryParse(principal?.FindFirstValue("sub"), out var accountId)
            || !Guid.TryParse(principal.FindFirstValue(JwtTokenService.SessionClaim), out var sessionId)
            || !int.TryParse(principal.FindFirstValue(JwtTokenService.SelectionVersionClaim), out var version)
            || string.IsNullOrEmpty(principal.FindFirstValue("jti")))
        {
            context.Fail("Claims obligatorios ausentes o con formato inválido.");
            return;
        }

        var tenantClaim = principal.FindFirstValue(JwtTokenService.TenantClaim);
        var membershipClaim = principal.FindFirstValue(JwtTokenService.MembershipClaim);
        Guid? tenantId = null;
        Guid? membershipId = null;
        if (tenantClaim is not null || membershipClaim is not null)
        {
            if (!Guid.TryParse(tenantClaim, out var parsedTenant) || !Guid.TryParse(membershipClaim, out var parsedMembership))
            {
                context.Fail("Claims de negocio incompletos o inválidos.");
                return;
            }

            tenantId = parsedTenant;
            membershipId = parsedMembership;
        }

        var sessions = context.HttpContext.RequestServices.GetRequiredService<IAuthSessionStore>();
        var time = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>();
        Core.Auth.SessionState? state;
        try
        {
            state = await sessions.GetAsync(sessionId, accountId, time.GetUtcNow(), context.HttpContext.RequestAborted);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            context.HttpContext.Items[UnavailableItem] = true;
            context.Fail("No fue posible validar la sesión.");
            return;
        }

        // La sesión persistida manda: una selección distinta (cambio de negocio) deja obsoleto el token.
        if (state is null || state.TenantId != tenantId || state.MembershipId != membershipId
            || state.SelectionVersion != version)
        {
            context.Fail("La sesión no está vigente o la selección de negocio cambió.");
            return;
        }

        context.HttpContext.Items[SessionItem] = state;
    }

    private static Task WriteChallengeAsync(JwtBearerChallengeContext context)
    {
        context.HandleResponse();
        return Write(
            context.HttpContext,
            StatusCodes.Status401Unauthorized,
            "La sesión no es válida o expiró. Inicia sesión nuevamente.");
    }

    private static Task WriteForbiddenAsync(ForbiddenContext context) =>
        Write(context.HttpContext, StatusCodes.Status403Forbidden, "No tienes permiso para esta operación.");

    private static Task Write(HttpContext http, int status, string message)
    {
        if (http.Items.ContainsKey(UnavailableItem))
        {
            status = StatusCodes.Status503ServiceUnavailable;
            message = "El servicio de autenticación no está disponible.";
        }

        http.Response.StatusCode = status;
        return http.Response.WriteAsJsonAsync(new ApiError(message));
    }
}
