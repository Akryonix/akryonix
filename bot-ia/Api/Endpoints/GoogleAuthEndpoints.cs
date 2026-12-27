using Akryonix.BotIa.Api.Auth;
using Akryonix.BotIa.Api.Contracts;
using Akryonix.BotIa.Core.Auth;
using Microsoft.AspNetCore.Mvc;

namespace Akryonix.BotIa.Api.Endpoints;

/// <summary>
/// Google Sign-In con ID tokens verificados solo por el backend. Política del piloto: solo cuentas ya vinculadas
/// inician sesión (nunca se crean cuentas ni negocios) y la vinculación es explícita, con contraseña actual.
/// Deshabilitado por defecto y fail-closed.
/// </summary>
public static class GoogleAuthEndpoints
{
    private const string Generic401 = "No fue posible iniciar sesión con Google.";

    public static IEndpointRouteBuilder MapGoogleAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/auth/google").WithTags("Auth");

        group.MapPost("/challenge", LoginChallengeAsync).RequireRateLimiting(AuthRateLimiting.Google).WithName("AuthGoogleChallenge");
        group.MapPost("/login", LoginAsync).RequireRateLimiting(AuthRateLimiting.Google).WithName("AuthGoogleLogin");
        group.MapPost("/link/challenge", LinkChallengeAsync)
            .RequireAuthorization(TenantOwnerRequirement.AccountPolicyName)
            .RequireRateLimiting(AuthRateLimiting.Google).WithName("AuthGoogleLinkChallenge");
        group.MapPost("/link", LinkAsync)
            .RequireAuthorization(TenantOwnerRequirement.AccountPolicyName)
            .RequireRateLimiting(AuthRateLimiting.Google).WithName("AuthGoogleLink");

        return endpoints;
    }

    private static void EnsureAvailable(AuthSettings settings)
    {
        if (!settings.GoogleEnabled || settings.GoogleClientId is null)
        {
            throw new GoogleAuthUnavailableException("El inicio de sesión con Google no está habilitado o está mal configurado.");
        }
    }

    private static Task<IResult> LoginChallengeAsync(
        [FromServices] AuthSettings settings,
        [FromServices] GoogleAuthService google,
        [FromServices] TimeProvider time,
        CancellationToken cancellationToken) =>
        AuthEndpoints.Guard(async () =>
        {
            EnsureAvailable(settings);
            var challenge = await google.CreateLoginChallengeAsync(time.GetUtcNow(), cancellationToken);
            return Results.Ok(GoogleChallengeResponse.From(challenge));
        });

    private static Task<IResult> LoginAsync(
        [FromBody] GoogleLoginRequest? request,
        [FromServices] AuthSettings settings,
        [FromServices] GoogleAuthService google,
        [FromServices] JwtTokenService jwt,
        [FromServices] TimeProvider time,
        CancellationToken cancellationToken) =>
        AuthEndpoints.Guard(async () =>
        {
            EnsureAvailable(settings);
            jwt.EnsureConfigured();
            var session = await google.LoginAsync(request?.ChallengeId, request?.IdToken, time.GetUtcNow(), cancellationToken);
            return session is null
                ? AuthEndpoints.Json(StatusCodes.Status401Unauthorized, Generic401)
                : Results.Ok(AuthSessionResponse.From(session, jwt.Issue(session.State)));
        });

    private static Task<IResult> LinkChallengeAsync(
        HttpContext http,
        [FromServices] AuthSettings settings,
        [FromServices] GoogleAuthService google,
        [FromServices] TimeProvider time,
        CancellationToken cancellationToken) =>
        AuthEndpoints.Guard(async () =>
        {
            EnsureAvailable(settings);
            if (AuthEndpoints.CurrentSession(http) is not { } session)
            {
                return AuthEndpoints.Json(StatusCodes.Status401Unauthorized, "La sesión no es válida o expiró.");
            }

            var (status, challenge) = await google.CreateLinkChallengeAsync(session, time.GetUtcNow(), cancellationToken);
            return status switch
            {
                GoogleLinkChallengeStatus.Created => Results.Ok(GoogleChallengeResponse.From(challenge!)),
                GoogleLinkChallengeStatus.AlreadyLinked =>
                    AuthEndpoints.Json(StatusCodes.Status409Conflict, "Tu cuenta ya tiene Google vinculado."),
                _ => AuthEndpoints.Json(StatusCodes.Status403Forbidden, "No es posible vincular Google con esta cuenta."),
            };
        });

    private static Task<IResult> LinkAsync(
        HttpContext http,
        [FromBody] GoogleLinkRequest? request,
        [FromServices] AuthSettings settings,
        [FromServices] GoogleAuthService google,
        [FromServices] TimeProvider time,
        CancellationToken cancellationToken) =>
        AuthEndpoints.Guard(async () =>
        {
            EnsureAvailable(settings);
            if (AuthEndpoints.CurrentSession(http) is not { } session)
            {
                return AuthEndpoints.Json(StatusCodes.Status401Unauthorized, "La sesión no es válida o expiró.");
            }

            var outcome = await google.LinkAsync(
                session, request?.ChallengeId, request?.IdToken, request?.Password, time.GetUtcNow(), cancellationToken);
            return outcome switch
            {
                GoogleLinkOutcome.Linked => Results.NoContent(),
                GoogleLinkOutcome.InvalidPassword =>
                    AuthEndpoints.Json(StatusCodes.Status403Forbidden, "La contraseña actual no es correcta."),
                GoogleLinkOutcome.InvalidGoogleToken =>
                    Results.BadRequest(new ApiError("La verificación de Google no es válida o expiró.")),
                GoogleLinkOutcome.EmailMismatch =>
                    Results.BadRequest(new ApiError("El correo de Google no coincide con el de tu cuenta.")),
                GoogleLinkOutcome.Conflict =>
                    AuthEndpoints.Json(StatusCodes.Status409Conflict, "No fue posible vincular esta cuenta de Google."),
                _ => AuthEndpoints.Json(StatusCodes.Status401Unauthorized, "La sesión no es válida o expiró."),
            };
        });
}
