namespace Akryonix.BotIa.Infrastructure.Tests.Database;

/// <summary>
/// Ids fijos del seed de desarrollo <c>database/seeds/002_dev_bot_configs_seed.sql</c>.
/// </summary>
public static class SeedData
{
    public static readonly Guid QuitoTenantId = Guid.Parse("00000000-0000-4000-a000-000000000001");
    public static readonly Guid CaracasTenantId = Guid.Parse("00000000-0000-4000-a000-000000000002");
    public static readonly Guid SantiagoTenantId = Guid.Parse("00000000-0000-4000-a000-000000000003");

    public static readonly Guid QuitoChannelId = Guid.Parse("00000000-0000-4000-b000-000000000001");

    public static readonly Guid QuitoBotId = Guid.Parse("00000000-0000-4000-c000-000000000001");
}
