using Akryonix.BotIa.Core.Conversations;
using Akryonix.BotIa.Infrastructure.Conversations;
using Akryonix.BotIa.Infrastructure.Tests.Database;
using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Tests.Conversations;

/// <summary>
/// Pruebas de integración del repositorio de conversaciones contra la base local de Docker.
/// Cada prueba crea su propio contacto y lo borra al terminar.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class PostgresConversationRepositoryTests(DatabaseFixture database)
{
    // Fechas con segundos exactos: PostgreSQL guarda microsegundos y .NET ticks de 100 ns.
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    private PostgresConversationRepository CreateRepository() => new(database.DataSource);

    private Task<TestContact> CreateQuitoContactAsync() =>
        TestContact.CreateAsync(database.DataSource, SeedData.QuitoTenantId, SeedData.QuitoChannelId);

    private static Conversation NewConversation(TestContact contact, DateTimeOffset receivedAt, bool isTest = false) =>
        Conversation.StartFromInbound(
            Guid.NewGuid(), contact.TenantId, contact.ChannelId, contact.Id, SeedData.QuitoBotId, isTest, receivedAt);

    [Fact]
    public async Task GetLatestAsync_WithoutConversations_ReturnsNull()
    {
        await using var contact = await CreateQuitoContactAsync();

        var latest = await CreateRepository().GetLatestAsync(
            contact.TenantId, contact.ChannelId, contact.Id, CancellationToken.None);

        Assert.Null(latest);
    }

    [Fact]
    public async Task AddAsync_ThenGetLatestAsync_ReturnsTheSameConversation()
    {
        await using var contact = await CreateQuitoContactAsync();
        var repository = CreateRepository();
        var conversation = NewConversation(contact, T0, isTest: true);

        await repository.AddAsync(conversation, CancellationToken.None);
        var stored = await repository.GetLatestAsync(contact.TenantId, contact.ChannelId, contact.Id, CancellationToken.None);

        Assert.Equal(conversation, stored);
    }

    [Fact]
    public async Task UpdateAsync_PersistsStateChangesAndDates()
    {
        await using var contact = await CreateQuitoContactAsync();
        var repository = CreateRepository();
        var conversation = NewConversation(contact, T0);
        await repository.AddAsync(conversation, CancellationToken.None);

        var updated = conversation
            .RegisterInbound(T0.AddMinutes(5))
            .RegisterOutbound(T0.AddMinutes(6))
            .HandOffToHuman(assignedUserId: null);
        await repository.UpdateAsync(updated, CancellationToken.None);

        var stored = await repository.GetLatestAsync(contact.TenantId, contact.ChannelId, contact.Id, CancellationToken.None);
        Assert.NotNull(stored);
        Assert.Equal(ConversationStatus.Human, stored.Status);
        Assert.Equal(T0.AddMinutes(5), stored.LastInboundAt);
        Assert.Equal(T0.AddMinutes(6), stored.LastMessageAt);
    }

    [Fact]
    public async Task GetLatestAsync_AfterClosing_ReturnsTheNewOpenConversation()
    {
        await using var contact = await CreateQuitoContactAsync();
        var repository = CreateRepository();

        var first = NewConversation(contact, T0);
        await repository.AddAsync(first, CancellationToken.None);
        await repository.UpdateAsync(first.Close(), CancellationToken.None);

        var second = NewConversation(contact, T0.AddDays(1));
        await repository.AddAsync(second, CancellationToken.None);

        var latest = await repository.GetLatestAsync(contact.TenantId, contact.ChannelId, contact.Id, CancellationToken.None);
        Assert.Equal(second.Id, latest?.Id);
        Assert.True(latest?.IsOpen);
    }

    [Fact]
    public async Task AddAsync_SecondOpenConversationForSameContact_IsRejectedByDatabase()
    {
        await using var contact = await CreateQuitoContactAsync();
        var repository = CreateRepository();
        await repository.AddAsync(NewConversation(contact, T0), CancellationToken.None);

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => repository.AddAsync(NewConversation(contact, T0.AddMinutes(1)), CancellationToken.None));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, exception.SqlState);
    }

    [Fact]
    public async Task UpdateAsync_UnknownConversation_Throws()
    {
        await using var contact = await CreateQuitoContactAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateRepository().UpdateAsync(NewConversation(contact, T0), CancellationToken.None));
    }

    [Fact]
    public async Task GetLatestAsync_FromAnotherTenant_DoesNotSeeTheConversation()
    {
        await using var contact = await CreateQuitoContactAsync();
        var repository = CreateRepository();
        await repository.AddAsync(NewConversation(contact, T0), CancellationToken.None);

        var fromCaracas = await repository.GetLatestAsync(
            SeedData.CaracasTenantId, contact.ChannelId, contact.Id, CancellationToken.None);

        Assert.Null(fromCaracas);
    }
}
