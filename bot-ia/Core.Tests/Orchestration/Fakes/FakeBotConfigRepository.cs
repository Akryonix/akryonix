using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.BotConfigs;

namespace Akryonix.BotIa.Core.Tests.Orchestration.Fakes;

/// <summary>Repositorio de bots en memoria para pruebas.</summary>
public sealed class FakeBotConfigRepository : IBotConfigRepository
{
    public List<BotConfig> Bots { get; } = [];

    public Task<IReadOnlyList<BotConfig>> GetActiveByTenantAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        IReadOnlyList<BotConfig> result = Bots.Where(bot => bot.TenantId == tenantId && bot.IsActive).ToList();
        return Task.FromResult(result);
    }
}
