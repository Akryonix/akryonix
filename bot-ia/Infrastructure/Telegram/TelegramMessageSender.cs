using System.Net.Http.Json;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Infrastructure.Persistence;
using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Telegram;

/// <summary>Envía respuestas de BotIA mediante <c>sendMessage</c> de Telegram.</summary>
public sealed class TelegramMessageSender(
    NpgsqlDataSource dataSource,
    HttpClient httpClient,
    TelegramOptions options) : IMessageSender
{
    private const string FindExternalUser = """
        SELECT external_user_id
        FROM contacts
        WHERE tenant_id = @tenant_id AND channel_id = @channel_id AND id = @contact_id
        """;

    /// <summary>Resuelve el chat bajo RLS y envía el texto.</summary>
    public async Task SendTextAsync(
        OutboundTextMessage message,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.BotToken))
        {
            throw new InvalidOperationException("Telegram:BotToken no está configurado.");
        }

        var chatId = await FindChatIdAsync(message, cancellationToken);
        var endpoint = $"https://api.telegram.org/bot{options.BotToken}/sendMessage";
        using var response = await httpClient.PostAsJsonAsync(
            endpoint,
            new { chat_id = chatId, text = message.Text },
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Telegram sendMessage devolvió HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
        }
    }

    private async Task<string> FindChatIdAsync(
        OutboundTextMessage message,
        CancellationToken cancellationToken)
    {
        await using var scope = await TenantTransaction.BeginAsync(
            dataSource,
            message.TenantId,
            cancellationToken);
        await using var command = scope.CreateCommand(FindExternalUser);
        command.Parameters.AddWithValue("tenant_id", message.TenantId);
        command.Parameters.AddWithValue("channel_id", message.ChannelId);
        command.Parameters.AddWithValue("contact_id", message.ContactId);

        var result = await command.ExecuteScalarAsync(cancellationToken);
        await scope.CommitAsync(cancellationToken);

        return result as string ?? throw new InvalidOperationException(
            "No se encontró el contacto de Telegram dentro del tenant y canal indicados.");
    }
}
