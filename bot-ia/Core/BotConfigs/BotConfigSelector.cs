namespace Akryonix.BotIa.Core.BotConfigs;

/// <summary>
/// Elige qué bot atiende un mensaje entrante.
/// Regla: el bot activo del canal; si no hay, el bot por defecto del tenant (sin canal).
/// La base garantiza como máximo uno de cada tipo
/// (índices uq_bot_configs_channel_active y uq_bot_configs_tenant_default).
/// </summary>
public static class BotConfigSelector
{
    /// <returns>El bot que debe atender, o <c>null</c> si el tenant no tiene ninguno activo.</returns>
    public static BotConfig? Select(IEnumerable<BotConfig> botConfigs, Guid tenantId, Guid channelId)
    {
        ArgumentNullException.ThrowIfNull(botConfigs);

        var activeTenantBots = botConfigs
            .Where(bot => bot.TenantId == tenantId && bot.IsActive)
            .ToList();

        return activeTenantBots.FirstOrDefault(bot => bot.ChannelId == channelId)
            ?? activeTenantBots.FirstOrDefault(bot => bot.IsTenantDefault);
    }
}
