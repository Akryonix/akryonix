using Akryonix.BotIa.Core.Conversations;
using Akryonix.BotIa.Core.Orchestration;
using Akryonix.BotIa.Infrastructure.BotConfigs;
using Akryonix.BotIa.Infrastructure.Conversations;
using Akryonix.BotIa.Infrastructure.Tests.Database;
using Akryonix.BotIa.Infrastructure.Tests.Fakes;

namespace Akryonix.BotIa.Infrastructure.Tests.Conversations;

/// <summary>
/// El orquestador de Core con los repositorios reales de PostgreSQL.
/// Solo el envío por WhatsApp y la IA son falsos.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class InboundMessageProcessorIntegrationTests(DatabaseFixture database)
{
    // Lunes 7 de diciembre de 2026, 15:00 UTC = 10:00 en Quito (dentro de horario).
    private static readonly DateTimeOffset MondayInHours = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ProcessAsync_WithRealDatabase_RepliesAndStoresTheConversation()
    {
        await using var contact = await TestContact.CreateAsync(
            database.DataSource, SeedData.QuitoTenantId, SeedData.QuitoChannelId);

        var conversations = new PostgresConversationRepository(database.DataSource);
        var sender = new RecordingMessageSender();
        var processor = new InboundMessageProcessor(
            new PostgresBotConfigRepository(database.DataSource),
            conversations,
            sender,
            new FixedReplyLlmProvider(),
            new FixedTimeProvider(MondayInHours));

        var result = await processor.ProcessAsync(new IncomingTextMessage(
            contact.TenantId, contact.ChannelId, contact.Id, "¿Tienen pan integral?", MondayInHours));

        Assert.Equal(InboundProcessingOutcome.Replied, result.Outcome);
        Assert.Equal(FixedReplyLlmProvider.ReplyText, Assert.Single(sender.Sent).Text);

        var stored = await conversations.GetLatestAsync(
            contact.TenantId, contact.ChannelId, contact.Id, CancellationToken.None);
        Assert.NotNull(stored);
        Assert.Equal(result.Conversation.Id, stored.Id);
        Assert.Equal(SeedData.QuitoBotId, stored.BotConfigId);
        Assert.Equal(ConversationStatus.Bot, stored.Status);
        Assert.Equal(MondayInHours, stored.LastInboundAt);
    }
}
