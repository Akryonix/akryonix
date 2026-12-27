using Akryonix.BotIa.Api.Auth;
using Akryonix.BotIa.Api.Contracts;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Akryonix.BotIa.Api.Endpoints;

/// <summary>
/// Autenticación por correo y contraseña: registro (deshabilitado por defecto), login, refresh rotativo, logout,
/// selección de negocio, verificación de correo y recuperación de contraseña. Rutas públicas con límite de
/// tasa; las de cuenta exigen un access JWT válido (de cuenta o de negocio).
/// </summary>
public static class AuthEndpoints
{
    private const string GenericAccepted = "Si la solicitud es válida, recibirás instrucciones por correo.";

    /// <summary>Registra las rutas <c>/api/auth</c>.</summary>
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/auth").WithTags("Auth");

        group.MapPost("/register", RegisterAsync).RequireRateLimiting(AuthRateLimiting.Register).WithName("AuthRegister");
        group.MapPost("/login", LoginAsync).RequireRateLimiting(AuthRateLimiting.Login).WithName("AuthLogin");
        group.MapPost("/refresh", RefreshAsync).RequireRateLimiting(AuthRateLimiting.Refresh).WithName("AuthRefresh");
        group.MapPost("/verify-email", VerifyEmailAsync).RequireRateLimiting(AuthRateLimiting.Verify).WithName("AuthVerifyEmail");
        group.MapPost("/resend-verification", ResendVerificationAsync)
            .RequireRateLimiting(AuthRateLimiting.Recovery).WithName("AuthResendVerification");
        group.MapPost("/forgot-password", ForgotPasswordAsync)
            .RequireRateLimiting(AuthRateLimiting.Recovery).WithName("AuthForgotPassword");
        group.MapPost("/reset-password", ResetPasswordAsync)
            .RequireRateLimiting(AuthRateLimiting.Verify).WithName("AuthResetPassword");

        group.MapPost("/logout", LogoutAsync).RequireAuthorization(TenantOwnerRequirement.AccountPolicyName).WithName("AuthLogout");
        group.MapGet("/me", MeAsync).RequireAuthorization(TenantOwnerRequirement.AccountPolicyName).WithName("AuthMe");
        group.MapGet("/tenants", TenantsAsync).RequireAuthorization(TenantOwnerRequirement.AccountPolicyName).WithName("AuthTenants");
        group.MapPost("/select-tenant", SelectTenantAsync)
            .RequireAuthorization(TenantOwnerRequirement.AccountPolicyName).WithName("AuthSelectTenant");

        endpoints.MapGoogleAuthEndpoints();
        return endpoints;
    }

    private static Task<IResult> RegisterAsync(
        [FromBody] RegisterRequest? request,
        [FromServices] AuthSettings settings,
        [FromServices] AuthenticationService auth,
        [FromServices] TimeProvider time,
        CancellationToken cancellationToken) =>
        Guard(async () =>
        {
            if (!settings.RegistrationEnabled)
            {
                return Json(StatusCodes.Status403Forbidden, "El registro público está deshabilitado durante el piloto.");
            }

            if (request is null)
            {
                return Results.BadRequest(new ApiError("El cuerpo de la solicitud es obligatorio."));
            }

            var plan = settings.RegistrationPlan
                ?? throw new AuthConfigurationException("El plan de registro no está configurado.");
            var fullName = !string.IsNullOrWhiteSpace(request.FullName)
                ? request.FullName
                : $"{request.FirstName} {request.LastName}".Trim();

            await auth.RegisterAsync(
                new RegistrationRequest(
                    request.Email, request.Password, fullName, request.BusinessName, request.Phone, request.Country),
                plan,
                time.GetUtcNow(),
                cancellationToken);
            return Results.Accepted(value: new AuthMessageResponse(
                "Revisa tu correo para verificar tu cuenta antes de iniciar sesión."));
        });

    private static Task<IResult> LoginAsync(
        [FromBody] LoginRequest? request,
        [FromServices] AuthenticationService auth,
        [FromServices] JwtTokenService jwt,
        [FromServices] TimeProvider time,
        CancellationToken cancellationToken) =>
        Guard(async () =>
        {
            if (request is null)
            {
                return Results.BadRequest(new ApiError("El cuerpo de la solicitud es obligatorio."));
            }

            jwt.EnsureConfigured();
            var result = await auth.LoginAsync(
                request.Identifier ?? request.Email, request.Password, time.GetUtcNow(), cancellationToken);
            return result.Outcome switch
            {
                LoginOutcome.Success => Results.Ok(AuthSessionResponse.From(result.Session!, jwt.Issue(result.Session!.State))),
                LoginOutcome.EmailNotVerified =>
                    Json(StatusCodes.Status403Forbidden, "Debes verificar tu correo electrónico antes de iniciar sesión."),
                _ => Json(StatusCodes.Status401Unauthorized, "Credenciales inválidas."),
            };
        });

    private static Task<IResult> RefreshAsync(
        [FromBody] RefreshRequest? request,
        [FromServices] AuthenticationService auth,
        [FromServices] JwtTokenService jwt,
        [FromServices] TimeProvider time,
        CancellationToken cancellationToken) =>
        Guard(async () =>
        {
            jwt.EnsureConfigured();
            var session = await auth.RefreshAsync(request?.RefreshToken, time.GetUtcNow(), cancellationToken);
            return session is null
                ? Json(StatusCodes.Status401Unauthorized, "La sesión no es válida o expiró. Inicia sesión nuevamente.")
                : Results.Ok(AuthSessionResponse.From(session, jwt.Issue(session.State)));
        });

    private static Task<IResult> LogoutAsync(
        HttpContext http,
        [FromServices] AuthenticationService auth,
        [FromServices] TimeProvider time,
        CancellationToken cancellationToken) =>
        Guard(async () =>
        {
            if (CurrentSession(http) is not { } session)
            {
                return Json(StatusCodes.Status401Unauthorized, "La sesión no es válida o expiró.");
            }

            await auth.LogoutAsync(session.SessionId, session.AccountId, time.GetUtcNow(), cancellationToken);
            return Results.NoContent();
        });

    private static Task<IResult> MeAsync(
        HttpContext http,
        [FromServices] AuthenticationService auth,
        [FromServices] IAuthAccountRepository accounts,
        CancellationToken cancellationToken) =>
        Guard(async () =>
        {
            if (CurrentSession(http) is not { } session)
            {
                return Json(StatusCodes.Status401Unauthorized, "La sesión no es válida o expiró.");
            }

            var account = await accounts.FindSummaryByIdAsync(session.AccountId, cancellationToken);
            if (account is null)
            {
                return Json(StatusCodes.Status401Unauthorized, "La sesión no es válida o expiró.");
            }

            var memberships = await auth.ListEligibleAsync(session.AccountId, cancellationToken);
            var selected = session.HasTenant ? memberships.FirstOrDefault(m => m.TenantId == session.TenantId) : null;
            return Results.Ok(new AuthMeResponse(
                AuthAccountResponse.From(account),
                selected is null && memberships.Count > 1,
                selected is null ? null : AuthTenantResponse.From(selected),
                memberships.Select(AuthTenantResponse.From).ToList()));
        });

    private static Task<IResult> TenantsAsync(
        HttpContext http,
        [FromServices] AuthenticationService auth,
        CancellationToken cancellationToken) =>
        Guard(async () =>
        {
            if (CurrentSession(http) is not { } session)
            {
                return Json(StatusCodes.Status401Unauthorized, "La sesión no es válida o expiró.");
            }

            var memberships = await auth.ListEligibleAsync(session.AccountId, cancellationToken);
            return Results.Ok(memberships.Select(AuthTenantResponse.From).ToList());
        });

    private static Task<IResult> SelectTenantAsync(
        HttpContext http,
        [FromBody] SelectTenantRequest? request,
        [FromServices] AuthenticationService auth,
        [FromServices] JwtTokenService jwt,
        [FromServices] TimeProvider time,
        CancellationToken cancellationToken) =>
        Guard(async () =>
        {
            if (CurrentSession(http) is not { } session)
            {
                return Json(StatusCodes.Status401Unauthorized, "La sesión no es válida o expiró.");
            }

            if (request?.TenantId is not { } tenantId || tenantId == Guid.Empty)
            {
                return Results.BadRequest(new ApiError("El negocio es obligatorio."));
            }

            jwt.EnsureConfigured();
            var selection = await auth.SelectTenantAsync(
                session.SessionId, session.AccountId, tenantId, time.GetUtcNow(), cancellationToken);
            return selection is null
                ? Json(StatusCodes.Status403Forbidden, "No tienes acceso a ese negocio.")
                : Results.Ok(AuthSelectionResponse.From(
                    jwt.Issue(selection.Value.State), AuthTenantResponse.From(selection.Value.Membership)));
        });

    private static Task<IResult> VerifyEmailAsync(
        [FromBody] TokenRequest? request,
        [FromServices] AuthenticationService auth,
        [FromServices] TimeProvider time,
        CancellationToken cancellationToken) =>
        Guard(async () =>
            await auth.VerifyEmailAsync(request?.Token, time.GetUtcNow(), cancellationToken)
                ? Results.Ok(new AuthMessageResponse("Correo verificado. Ya puedes iniciar sesión."))
                : Results.BadRequest(new ApiError("El enlace de verificación es inválido o venció.")));

    private static Task<IResult> ResendVerificationAsync(
        [FromBody] EmailRequest? request,
        [FromServices] AuthenticationService auth,
        [FromServices] TimeProvider time,
        CancellationToken cancellationToken) =>
        Guard(async () =>
        {
            if (!EmailAddress.TryParse(request?.Email, out var email))
            {
                return Results.BadRequest(new ApiError("El correo electrónico no es válido."));
            }

            await auth.ResendVerificationAsync(email!, time.GetUtcNow(), cancellationToken);
            return Results.Accepted(value: new AuthMessageResponse(GenericAccepted));
        });

    private static Task<IResult> ForgotPasswordAsync(
        [FromBody] EmailRequest? request,
        [FromServices] AuthenticationService auth,
        [FromServices] TimeProvider time,
        CancellationToken cancellationToken) =>
        Guard(async () =>
        {
            if (!EmailAddress.TryParse(request?.Email, out var email))
            {
                return Results.BadRequest(new ApiError("El correo electrónico no es válido."));
            }

            await auth.ForgotPasswordAsync(email!, time.GetUtcNow(), cancellationToken);
            return Results.Accepted(value: new AuthMessageResponse(GenericAccepted));
        });

    private static Task<IResult> ResetPasswordAsync(
        [FromBody] ResetPasswordRequest? request,
        [FromServices] AuthenticationService auth,
        [FromServices] TimeProvider time,
        CancellationToken cancellationToken) =>
        Guard(async () =>
            await auth.ResetPasswordAsync(request?.Token, request?.Password, time.GetUtcNow(), cancellationToken)
                ? Results.Ok(new AuthMessageResponse("Contraseña actualizada. Inicia sesión con tu nueva contraseña."))
                : Results.BadRequest(new ApiError("El enlace de recuperación es inválido o venció.")));

    internal static SessionState? CurrentSession(HttpContext http) =>
        http.Items[JwtBearerConfigurator.SessionItem] as SessionState;

    internal static IResult Json(int status, string message) =>
        Results.Json(new ApiError(message), statusCode: status);

    /// <summary>Traduce fallos de dominio y de infraestructura a respuestas seguras; falla cerrado ante persistencia caída.</summary>
    internal static async Task<IResult> Guard(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (AuthValidationException exception)
        {
            return Results.BadRequest(new ApiError(exception.Message));
        }
        catch (AuthConflictException exception) when (exception.Reason == AuthConflictReason.BusinessSlugAlreadyExists)
        {
            return Json(StatusCodes.Status409Conflict, "No fue posible completar el registro. Intenta nuevamente.");
        }
        catch (Exception exception) when (exception is AuthEmailUnavailableException or AuthBusyException
                                              or AuthConfigurationException or AuthConflictException or GoogleAuthUnavailableException
                                              or NpgsqlException or InvalidOperationException)
        {
            return Json(StatusCodes.Status503ServiceUnavailable, "El servicio de autenticación no está disponible.");
        }
    }
}
