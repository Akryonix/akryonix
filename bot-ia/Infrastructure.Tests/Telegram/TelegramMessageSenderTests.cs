using System.Text.Json;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Infrastructure.Telegram;
using Akryonix.BotIa.Infrastructure.Tests.Database;
using Akryonix.BotIa.Infrastructure.Tests.Fakes;

namespace Akryonix.BotIa.Infrastructure.Tests.Telegram;

[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class TelegramMessageSenderTests(DatabaseFixture database)
{
    [Fact]
    public async Task SendTextAsync_ContactInTenant_SendsToExternalChatId()
    {
        await using var contact = await TestContact.CreateAsync(
            database.DataSource,
            SeedData.QuitoTenantId,
            SeedData.QuitoChannelId);
        var handler = new RecordingHttpMessageHandler("""{"ok":true,"result":{}}""");
        using var httpClient = new HttpClient(handler);
        var sender = new TelegramMessageSender(
            database.DataSource,
            httpClient,
            new TelegramOptions { BotToken = "test-token" });

        await sender.SendTextAsync(
            new OutboundTextMessage(
                contact.TenantId,
                contact.ChannelId,
                Guid.NewGuid(),
                contact.Id,
                "Respuesta de prueba"),
            CancellationToken.None);

        Assert.Equal(
            "https://api.telegram.org/bottest-token/sendMessage",
            handler.RequestUri!.ToString());
        using var body = JsonDocument.Parse(handler.RequestBody!);
        Assert.Equal($"test-{contact.Id:N}", body.RootElement.GetProperty("chat_id").GetString());
        Assert.Equal("Respuesta de prueba", body.RootElement.GetProperty("text").GetString());
    }
}
