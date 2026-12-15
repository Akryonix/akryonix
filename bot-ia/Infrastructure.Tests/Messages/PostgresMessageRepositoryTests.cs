using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Conversations;
using Akryonix.BotIa.Core.Messages;
using Akryonix.BotIa.Infrastructure.Conversations;
using Akryonix.BotIa.Infrastructure.Messages;
using Akryonix.BotIa.Infrastructure.Tests.Database;

namespace Akryonix.BotIa.Infrastructure.Tests.Messages;

/// <summary>
/// Pruebas de integración del repositorio de mensajes contra la base local de Docker.
/// Cada prueba crea su contacto y su conversación, y los borra al terminar.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class PostgresMessageRepositoryTests(DatabaseFixture database)
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    private PostgresMessageRepository CreateRepository() => new(database.DataSource);

    private async Task<Conversation> CreateConversationAsync(TestContact contact)
    {
        var conversation = Conversation.StartFromInbound(
            Guid.NewGuid(), contact.TenantId, contact.ChannelId, contact.Id, SeedData.QuitoBotId, isTest: false, T0);
        await new PostgresConversationRepository(database.DataSource).AddAsync(conversation, CancellationToken.None);
        return conversation;
    }

    private Task<TestContact> CreateQuitoContactAsync() =>
        TestContact.CreateAsync(database.DataSource, SeedData.QuitoTenantId, SeedData.QuitoChannelId);

    [Fact]
    public async Task AddAsync_ThenList_ReturnsTheMessagesInOrder()
    {
        await using var contact = await CreateQuitoContactAsync();
        var conversation = await CreateConversationAsync(contact);
        var repository = CreateRepository();

        var inbound = Message.InboundText(
            Guid.NewGuid(), conversation.TenantId, conversation.Id, "Hola", $"wamid.{Guid.NewGuid():N}", T0);
        var reply = Message.OutboundText(
            Guid.NewGuid(), conversation.TenantId, conversation.Id, MessageSenderType.Bot, "¿En qué te ayudo?",
            T0.AddSeconds(2), new LlmResponse("¿En qué te ayudo?", InputTokens: 120, OutputTokens: 30));

        Assert.True(await repository.AddAsync(inbound, CancellationToken.None));
        Assert.True(await repository.AddAsync(reply, CancellationToken.None));

        var stored = await repository.ListByConversationAsync(conversation.TenantId, conversation.Id, CancellationToken.None);

        Assert.Equal(new[] { inbound, reply }, stored);
    }

    [Fact]
    public async Task ListRecentByConversationAsync_ReturnsTheLastMessagesFromOldestToNewest()
    {
        await using var contact = await CreateQuitoContactAsync();
        var conversation = await CreateConversationAsync(contact);
        var repository = CreateRepository();

        for (var i = 1; i <= 5; i++)
        {
            await repository.AddAsync(
                Message.InboundText(
                    Guid.NewGuid(), conversation.TenantId, conversation.Id, $"Mensaje {i}", null, T0.AddSeconds(i)),
                CancellationToken.None);
        }

        var recent = await repository.ListRecentByConversationAsync(
            conversation.TenantId, conversation.Id, limit: 3, CancellationToken.None);

        Assert.Equal(new[] { "Mensaje 3", "Mensaje 4", "Mensaje 5" }, recent.Select(m => m.Content));
    }

    [Fact]
    public async Task ListRecentByConversationAsync_FromAnotherTenant_ReturnsEmpty()
    {
        await using var contact = await CreateQuitoContactAsync();
        var conversation = await CreateConversationAsync(contact);
        var repository = CreateRepository();
        await repository.AddAsync(
            Message.InboundText(Guid.NewGuid(), conversation.TenantId, conversation.Id, "Hola", null, T0),
            CancellationToken.None);

        var recent = await repository.ListRecentByConversationAsync(
            SeedData.CaracasTenantId, conversation.Id, limit: 10, CancellationToken.None);

        Assert.Empty(recent);
    }

    [Fact]
    public async Task AddAsync_SameExternalIdTwice_SecondIsIgnored()
    {
        await using var contact = await CreateQuitoContactAsync();
        var conversation = await CreateConversationAsync(contact);
        var repository = CreateRepository();
        var externalId = $"wamid.{Guid.NewGuid():N}";

        var first = await repository.AddAsync(
            Message.InboundText(Guid.NewGuid(), conversation.TenantId, conversation.Id, "Hola", externalId, T0),
            CancellationToken.None);
        var second = await repository.AddAsync(
            Message.InboundText(Guid.NewGuid(), conversation.TenantId, conversation.Id, "Hola", externalId, T0),
            CancellationToken.None);

        Assert.True(first);
        Assert.False(second);
        Assert.Single(await repository.ListByConversationAsync(conversation.TenantId, conversation.Id, CancellationToken.None));
    }

    [Fact]
    public async Task ExistsByExternalIdAsync_FindsOnlyInTheSameTenant()
    {
        await using var contact = await CreateQuitoContactAsync();
        var conversation = await CreateConversationAsync(contact);
        var repository = CreateRepository();
        var externalId = $"wamid.{Guid.NewGuid():N}";
        await repository.AddAsync(
            Message.InboundText(Guid.NewGuid(), conversation.TenantId, conversation.Id, "Hola", externalId, T0),
            CancellationToken.None);

        Assert.True(await repository.ExistsByExternalIdAsync(SeedData.QuitoTenantId, externalId, CancellationToken.None));
        Assert.False(await repository.ExistsByExternalIdAsync(SeedData.CaracasTenantId, externalId, CancellationToken.None));
        Assert.False(await repository.ExistsByExternalIdAsync(SeedData.QuitoTenantId, "wamid.no-existe", CancellationToken.None));
    }

    [Fact]
    public async Task ListByConversationAsync_FromAnotherTenant_ReturnsEmpty()
    {
        await using var contact = await CreateQuitoContactAsync();
        var conversation = await CreateConversationAsync(contact);
        var repository = CreateRepository();
        await repository.AddAsync(
            Message.InboundText(Guid.NewGuid(), conversation.TenantId, conversation.Id, "Hola", null, T0),
            CancellationToken.None);

        var fromCaracas = await repository.ListByConversationAsync(
            SeedData.CaracasTenantId, conversation.Id, CancellationToken.None);

        Assert.Empty(fromCaracas);
    }
}
