using System.Text;
using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Api.Auth;

/// <summary>
/// Configuración de autenticación leída de forma diferida (secretos o variables de entorno, sección
/// <c>Auth</c>). No hay secreto de firma por defecto: sin él, emitir y validar JWT falla cerrado.
/// </summary>
public sealed class AuthSettings(IConfiguration configuration)
{
    public const int MinimumSigningKeyBytes = 32;

    /// <summary>Vigencia aprobada del access JWT.</summary>
    public static readonly TimeSpan AccessTokenLifetime = TimeSpan.FromMinutes(15);

    public string Issuer => NonEmpty(configuration["Auth:Jwt:Issuer"]) ?? "akryonix-api";

    public string Audience => NonEmpty(configuration["Auth:Jwt:Audience"]) ?? "akryonix-dashboard";

    /// <summary>Clave de firma HMAC, o <c>null</c> si no está configurada o es demasiado corta.</summary>
    public byte[]? SigningKey
    {
        get
        {
            var configured = configuration["Auth:Jwt:SigningKey"];
            if (string.IsNullOrWhiteSpace(configured))
            {
                return null;
            }

            var bytes = Encoding.UTF8.GetBytes(configured);
            return bytes.Length >= MinimumSigningKeyBytes ? bytes : null;
        }
    }

    /// <summary>Google deshabilitado por defecto.</summary>
    public bool GoogleEnabled => bool.TryParse(configuration["Auth:Google:Enabled"], out var enabled) && enabled;

    /// <summary>Client ID de Google (no secreto), o <c>null</c> si falta o es inválido.</summary>
    public string? GoogleClientId
    {
        get
        {
            var value = configuration["Auth:Google:ClientId"]?.Trim();
            return string.IsNullOrEmpty(value) || value.Length > 256 || value.Any(char.IsWhiteSpace) ? null : value;
        }
    }

    public bool RegistrationEnabled => bool.TryParse(configuration["Auth:Registration:Enabled"], out var enabled) && enabled;

    /// <summary>Plan y período del registro, o <c>null</c> si la configuración está incompleta o es inválida.</summary>
    public RegistrationPlan? RegistrationPlan
    {
        get
        {
            var section = configuration.GetSection("Auth:Registration");
            if (!Guid.TryParse(section["PlanId"], out var planId) || planId == Guid.Empty
                || !int.TryParse(section["PeriodDays"], out var periodDays) || periodDays <= 0)
            {
                return null;
            }

            var status = section["SubscriptionStatus"]?.Trim().ToLowerInvariant();
            int? trialDays = int.TryParse(section["TrialDays"], out var trial) && trial > 0 ? trial : null;
            return status switch
            {
                "active" => new RegistrationPlan(planId, ProvisionedSubscriptionStatus.Active, null, periodDays),
                "trialing" when trialDays is not null =>
                    new RegistrationPlan(planId, ProvisionedSubscriptionStatus.Trialing, trialDays, periodDays),
                _ => null,
            };
        }
    }

    /// <summary>Iteraciones PBKDF2-HMAC-SHA512; nunca menos de 100 000.</summary>
    public int PasswordIterations =>
        int.TryParse(configuration["Auth:Password:Iterations"], out var value) && value >= 100_000 ? value : 210_000;

    public int MaxConcurrentPasswordOperations =>
        int.TryParse(configuration["Auth:Password:MaxConcurrency"], out var value) && value > 0 ? value : 4;

    public int RateLimitPerMinute(string category, int fallback) =>
        int.TryParse(configuration[$"Auth:RateLimits:{category}"], out var value) && value > 0 ? value : fallback;

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
