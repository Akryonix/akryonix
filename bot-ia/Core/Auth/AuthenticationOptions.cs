namespace Akryonix.BotIa.Core.Auth;

/// <summary>Duraciones de sesión y tokens de un solo uso aprobadas para el piloto.</summary>
public sealed record AuthenticationOptions
{
    public TimeSpan SessionLifetime { get; init; } = TimeSpan.FromDays(7);

    public TimeSpan VerificationLifetime { get; init; } = TimeSpan.FromHours(24);

    public TimeSpan ResetLifetime { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>Intervalo mínimo entre emisiones de tokens para una misma cuenta y propósito.</summary>
    public TimeSpan MinimumIssueInterval { get; init; } = TimeSpan.FromSeconds(60);
}
