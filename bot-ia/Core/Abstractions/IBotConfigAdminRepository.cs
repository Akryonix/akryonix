using Akryonix.BotIa.Core.BotConfigs;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>Operaciones administrativas de configuraciÃ³n de bots.</summary>
public interface IBotConfigAdminRepository
{
    /// <summary>Devuelve todos los bots del tenant.</summary>
    Task<IReadOnlyList<BotConfig>> GetAllAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Busca un bot por id dentro del tenant.</summary>
    Task<BotConfig?> GetByIdAsync(Guid tenantId, Guid botId, CancellationToken cancellationToken);

    /// <summary>Crea un bot validado.</summary>
    Task<BotConfig> CreateAsync(BotConfig bot, CancellationToken cancellationToken);

    /// <summary>Actualiza un bot del tenant o devuelve <c>null</c> si no existe.</summary>
    Task<BotConfig?> UpdateAsync(BotConfig bot, CancellationToken cancellationToken);
}
