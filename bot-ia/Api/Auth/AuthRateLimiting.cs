using System.Threading.RateLimiting;
using Akryonix.BotIa.Api.Contracts;
using Microsoft.AspNetCore.RateLimiting;

namespace Akryonix.BotIa.Api.Auth;

/// <summary>
/// Límites por dirección de origen y ventana de un minuto para login, registro, verificación, recuperación y
/// refresco (configurables en <c>Auth:RateLimits</c>). Los valores se leen al crear cada partición.
/// </summary>
public static class AuthRateLimiting
{
    public const string Login = "auth-login";
    public const string Register = "auth-register";
    public const string Verify = "auth-verify";
    public const string Recovery = "auth-recovery";
    public const string Refresh = "auth-refresh";
    public const string Google = "auth-google";

    public static void Configure(RateLimiterOptions options)
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.OnRejected = async (context, cancellationToken) =>
        {
            context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            {
                context.HttpContext.Response.Headers.RetryAfter =
                    ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            await context.HttpContext.Response.WriteAsJsonAsync(
                new ApiError("Demasiadas solicitudes. Intenta nuevamente en unos minutos."),
                cancellationToken);
        };

        Add(options, Login, "Login", 10);
        Add(options, Register, "Register", 5);
        Add(options, Verify, "Verify", 10);
        Add(options, Recovery, "Recovery", 5);
        Add(options, Refresh, "Refresh", 30);
        Add(options, Google, "Google", 20);
    }

    private static void Add(RateLimiterOptions options, string policy, string key, int fallback) =>
        options.AddPolicy(policy, context =>
        {
            var settings = context.RequestServices.GetRequiredService<AuthSettings>();
            var address = context.Connection.RemoteIpAddress?.ToString() ?? "desconocida";
            return RateLimitPartition.GetFixedWindowLimiter(
                $"{policy}:{address}",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = settings.RateLimitPerMinute(key, fallback),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                });
        });
}
