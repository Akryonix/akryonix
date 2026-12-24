namespace Akryonix.BotIa.Core.Auth;

/// <summary>
/// Plan y período de suscripción del registro, definidos por el servidor (configuración). No existen valores
/// comerciales por defecto: todos los campos los aporta quien administra el despliegue.
/// </summary>
public sealed record RegistrationPlan(
    Guid PlanId,
    ProvisionedSubscriptionStatus Status,
    int? TrialDays,
    int PeriodDays);
