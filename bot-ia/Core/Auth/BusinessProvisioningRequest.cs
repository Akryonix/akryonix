using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Akryonix.BotIa.Core.Auth;

/// <summary>Estado inicial de la suscripción, definido por el servidor (nunca por el solicitante).</summary>
public enum ProvisionedSubscriptionStatus
{
    Trialing,
    Active,
}

/// <summary>
/// Solicitud interna para crear, de forma atómica, una cuenta nueva, su negocio y la membresía <c>owner</c>.
/// El plan y el período son explícitos: no existen valores comerciales por defecto. Nunca vincula una cuenta
/// existente. La credencial no se serializa.
/// </summary>
public sealed partial record BusinessProvisioningRequest
{
    private BusinessProvisioningRequest()
    {
    }

    public required EmailAddress Email { get; init; }

    [JsonIgnore]
    public PasswordHash? PasswordHash { get; init; }

    public DateTimeOffset? EmailVerifiedAt { get; init; }

    public required string FullName { get; init; }

    public string? Phone { get; init; }

    public string? Country { get; init; }

    public required string BusinessName { get; init; }

    /// <summary>Identificador único del negocio: minúsculas, dígitos y guiones.</summary>
    public required string BusinessSlug { get; init; }

    public required Guid PlanId { get; init; }

    public required ProvisionedSubscriptionStatus SubscriptionStatus { get; init; }

    public DateTimeOffset? TrialEndsAt { get; init; }

    public required DateTimeOffset PeriodStart { get; init; }

    public required DateTimeOffset PeriodEnd { get; init; }

    public static BusinessProvisioningRequest Create(
        EmailAddress email,
        PasswordHash? passwordHash,
        DateTimeOffset? emailVerifiedAt,
        string fullName,
        string? phone,
        string? country,
        string businessName,
        string businessSlug,
        Guid planId,
        ProvisionedSubscriptionStatus subscriptionStatus,
        DateTimeOffset? trialEndsAt,
        DateTimeOffset periodStart,
        DateTimeOffset periodEnd)
    {
        ArgumentNullException.ThrowIfNull(email);
        fullName = Required(fullName, 160, "El nombre de la persona");
        businessName = Required(businessName, 160, "El nombre del negocio");
        if (string.IsNullOrEmpty(businessSlug) || businessSlug.Length > 120 || !Slug().IsMatch(businessSlug))
        {
            throw new AuthValidationException("El identificador del negocio no es válido.");
        }

        if (planId == Guid.Empty)
        {
            throw new AuthValidationException("El plan es obligatorio.");
        }

        if (!Enum.IsDefined(subscriptionStatus))
        {
            throw new AuthValidationException("El estado de la suscripción no es válido.");
        }

        if (subscriptionStatus == ProvisionedSubscriptionStatus.Trialing && trialEndsAt is null)
        {
            throw new AuthValidationException("Una suscripción de prueba requiere su fecha de fin.");
        }

        if (periodEnd <= periodStart)
        {
            throw new AuthValidationException("El período de suscripción no es válido.");
        }

        return new BusinessProvisioningRequest
        {
            Email = email,
            PasswordHash = passwordHash,
            EmailVerifiedAt = emailVerifiedAt,
            FullName = fullName,
            Phone = Optional(phone, 40, "El teléfono"),
            Country = Optional(country, 10, "El país"),
            BusinessName = businessName,
            BusinessSlug = businessSlug,
            PlanId = planId,
            SubscriptionStatus = subscriptionStatus,
            TrialEndsAt = trialEndsAt,
            PeriodStart = periodStart,
            PeriodEnd = periodEnd,
        };
    }

    private static string Required(string? value, int maxLength, string name)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > maxLength)
        {
            throw new AuthValidationException($"{name} es obligatorio y no puede superar {maxLength} caracteres.");
        }

        return trimmed;
    }

    private static string? Optional(string? value, int maxLength, string name)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length <= maxLength
            ? trimmed
            : throw new AuthValidationException($"{name} no puede superar {maxLength} caracteres.");
    }

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex Slug();
}

/// <summary>Identificadores creados por el aprovisionamiento.</summary>
public sealed record ProvisionedBusiness(Guid AccountId, Guid TenantId, Guid MembershipId);
