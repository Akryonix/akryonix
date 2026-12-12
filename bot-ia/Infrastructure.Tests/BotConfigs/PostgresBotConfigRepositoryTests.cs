using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Infrastructure.BotConfigs;
using Akryonix.BotIa.Infrastructure.Persistence;
using Akryonix.BotIa.Infrastructure.Tests.Database;
using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Tests.BotConfigs;

/// <summary>
/// Pruebas de integración contra la base local de Docker con el seed de desarrollo.
/// Requieren la base levantada: docker compose -f infra/docker-compose.yml up -d
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class PostgresBotConfigRepositoryTests(DatabaseFixture database)
{
    private PostgresBotConfigRepository CreateRepository() => new(database.DataSource);

    [Fact]
    public async Task GetActiveByTenantAsync_Quito_ReturnsItsBotWithParsedConfiguration()
    {
        var bots = await CreateRepository().GetActiveByTenantAsync(SeedData.QuitoTenantId, CancellationToken.None);

        var bot = Assert.Single(bots);
        Assert.Equal(SeedData.QuitoBotId, bot.Id);
        Assert.Equal(SeedData.QuitoTenantId, bot.TenantId);
        Assert.Equal(SeedData.QuitoChannelId, bot.ChannelId);
        Assert.Equal("Bot Quito", bot.Name);
        Assert.True(bot.IsActive);
        Assert.Equal(EnabledTools.All, bot.EnabledTools);

        Assert.Equal("America/Guayaquil", bot.BusinessHours.TimeZoneId);
        Assert.Equal(BusinessHoursMode.HandoffOnly, bot.BusinessHours.Mode);
        Assert.Equal(TimeRange.Parse("09:00", "13:00"), Assert.Single(bot.BusinessHours.Days[DayOfWeek.Saturday]));
        Assert.False(bot.BusinessHours.Days.ContainsKey(DayOfWeek.Sunday));
    }

    [Theory]
    [InlineData("00000000-0000-4000-a000-000000000001", "America/Guayaquil")]
    [InlineData("00000000-0000-4000-a000-000000000002", "America/Caracas")]
    [InlineData("00000000-0000-4000-a000-000000000003", "America/Santiago")]
    public async Task GetActiveByTenantAsync_ReturnsOnlyBotsOfThatTenant(string tenant, string expectedTimeZone)
    {
        var tenantId = Guid.Parse(tenant);

        var bots = await CreateRepository().GetActiveByTenantAsync(tenantId, CancellationToken.None);

        Assert.NotEmpty(bots);
        Assert.All(bots, bot => Assert.Equal(tenantId, bot.TenantId));
        Assert.Equal(expectedTimeZone, bots[0].BusinessHours.TimeZoneId);
    }

    [Fact]
    public async Task GetActiveByTenantAsync_UnknownTenant_ReturnsEmpty()
    {
        var bots = await CreateRepository().GetActiveByTenantAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.Empty(bots);
    }

    [Fact]
    public async Task LoadedBot_WorksWithCoreScheduleRule()
    {
        var bot = Assert.Single(
            await CreateRepository().GetActiveByTenantAsync(SeedData.QuitoTenantId, CancellationToken.None));

        // Lunes 7 de diciembre de 2026, 15:00 UTC = 10:00 en Quito: abierto.
        Assert.True(bot.BusinessHours.IsOpenAt(new DateTimeOffset(2026, 12, 7, 15, 0, 0, TimeSpan.Zero)));

        // Domingo 13 de diciembre de 2026, 15:00 UTC: cerrado.
        Assert.False(bot.BusinessHours.IsOpenAt(new DateTimeOffset(2026, 12, 13, 15, 0, 0, TimeSpan.Zero)));
    }

    // ---------- Aislamiento por tenant (RLS) ----------

    [Fact]
    public async Task Rls_WithoutTenant_SeesNoBots()
    {
        await using var connection = await database.DataSource.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM bot_configs", connection);

        var count = (long)(await command.ExecuteScalarAsync())!;

        Assert.Equal(0, count);
    }

    [Fact]
    public async Task Rls_WithAnotherTenant_CannotSeeQuitoBots()
    {
        await using var scope = await TenantTransaction.BeginAsync(
            database.DataSource, SeedData.CaracasTenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("SELECT count(*) FROM bot_configs WHERE tenant_id = @tenant_id");
        command.Parameters.AddWithValue("tenant_id", SeedData.QuitoTenantId);

        var count = (long)(await command.ExecuteScalarAsync())!;

        Assert.Equal(0, count);
    }
}
