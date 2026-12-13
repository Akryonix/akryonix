using Akryonix.BotIa.Core.BotConfigs;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Acceso a la configuración de los bots (tabla <c>bot_configs</c>). Lo implementa Infrastructure.
/// </summary>
public interface IBotConfigRepository
{
    /// <summary>Devuelve los bots activos del tenant (los del canal y el bot por defecto).</summary>
    Task<IReadOnlyList<BotConfig>> GetActiveByTenantAsync(Guid tenantId, CancellationToken cancellationToken);

}
