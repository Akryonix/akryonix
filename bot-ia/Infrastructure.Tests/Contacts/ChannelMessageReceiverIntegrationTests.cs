using Akryonix.BotIa.Core.Messages;
using Akryonix.BotIa.Core.Orchestration;
using Akryonix.BotIa.Infrastructure.BotConfigs;
using Akryonix.BotIa.Infrastructure.Catalog;
using Akryonix.BotIa.Infrastructure.Contacts;
using Akryonix.BotIa.Infrastructure.Conversations;
using Akryonix.BotIa.Infrastructure.Messages;
using Akryonix.BotIa.Infrastructure.Tests.Database;
using Akryonix.BotIa.Infrastructure.Tests.Fakes;

namespace Akryonix.BotIa.Infrastructure.Tests.Contacts;

/// <summary>
/// Flujo completo desde el número del cliente: crea el contacto, la conversación y los mensajes en la
/// base real. Solo el envío por WhatsApp y la IA son falsos.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class ChannelMessageReceiverIntegrationTests(DatabaseFixture database)
{
    // Lunes 7 de diciembre de 2026, 15:00 UTC = 10:00 en Quito (dentro de horario).
    private static readonly DateTimeOffset MondayInHours = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ReceiveAsync_NewCustomer_CreatesContactConversationAndHistory()
    {
        var messages = new PostgresMessageRepository(database.DataSource);
        var sender = new RecordingMessageSender();
        var receiver = new ChannelMessageReceiver(
            new PostgresContactRepository(database.DataSource),
            new InboundMessageProcessor(
                new PostgresBotConfigRepository(database.DataSource),
                new PostgresConversationRepository(database.DataSource),
                messages,
                sender,
                new BotReplyGenerator(
                    new PostgresProductRepository(database.DataSource),
                    new FixedReplyLlmProvider()),
                new FixedTimeProvider(MondayInHours)));

        var externalUserId = $"test-{Guid.NewGuid():N}";
        var message = new IncomingChannelTextMessage(
            SeedData.QuitoTenantId, SeedData.QuitoChannelId, externalUserId, "Ana", Phone: null,
            "¿Tienen pan integral?", $"wamid.{Guid.NewGuid():N}", MondayInHours);

        var result = await receiver.ReceiveAsync(message);

        try
        {
            Assert.Equal(InboundProcessingOutcome.Replied, result.Outcome);
            Assert.Single(sender.Sent);

            var history = await messages.ListByConversationAsync(
                SeedData.QuitoTenantId, result.Conversation.Id, CancellationToken.None);
            Assert.Equal(
                new[] { MessageSenderType.Contact, MessageSenderType.Bot },
                history.Select(m => m.SenderType));

            // WhatsApp reenvía el mismo mensaje: no se responde dos veces.
            var duplicate = await receiver.ReceiveAsync(message);
            Assert.Equal(InboundProcessingOutcome.Duplicate, duplicate.Outcome);
            Assert.Single(sender.Sent);
        }
        finally
        {
            await TestContact.DeleteAsync(database.DataSource, SeedData.QuitoTenantId, result.Conversation.ContactId);
        }
    }
}
