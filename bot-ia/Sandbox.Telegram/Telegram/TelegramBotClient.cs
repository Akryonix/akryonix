using System.Net.Http.Json;
using System.Text.Json;

namespace Akryonix.BotIa.Sandbox.Telegram.Telegram;

/// <summary>Cliente mínimo de Telegram para long polling y mensajes administrativos.</summary>
public sealed class TelegramBotClient(HttpClient httpClient, string botToken)
{
    /// <summary>Elimina cualquier webhook para habilitar <c>getUpdates</c>.</summary>
    public async Task DeleteWebhookAsync(CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsJsonAsync(
            Endpoint("deleteWebhook"),
            new { drop_pending_updates = false },
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    /// <summary>Espera nuevas actualizaciones durante hasta 30 segundos.</summary>
    public async Task<IReadOnlyList<TelegramUpdate>> GetUpdatesAsync(
        long offset,
        CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsJsonAsync(
            Endpoint("getUpdates"),
            new { offset, timeout = 30, allowed_updates = new[] { "message" } },
            cancellationToken);
        var document = await ReadSuccessAsync(response, cancellationToken);
        using (document)
        {
            return document.RootElement.GetProperty("result")
                .EnumerateArray()
                .Select(ParseUpdate)
                .ToArray();
        }
    }

    /// <summary>Envía texto directamente, dividiéndolo para respetar el límite de Telegram.</summary>
    public async Task SendTextAsync(long chatId, string text, CancellationToken cancellationToken)
    {
        const int maxLength = 4000;
        var remaining = text;

        while (remaining.Length > 0)
        {
            var length = Math.Min(maxLength, remaining.Length);
            var chunk = remaining[..length];
            remaining = remaining[length..];

            using var response = await httpClient.PostAsJsonAsync(
                Endpoint("sendMessage"),
                new { chat_id = chatId, text = chunk },
                cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
        }
    }

    private string Endpoint(string method)
    {
        if (string.IsNullOrWhiteSpace(botToken))
        {
            throw new InvalidOperationException("Telegram:BotToken no está configurado.");
        }

        return $"https://api.telegram.org/bot{botToken}/{method}";
    }

    private static TelegramUpdate ParseUpdate(JsonElement update)
    {
        var updateId = update.GetProperty("update_id").GetInt64();
        if (!update.TryGetProperty("message", out var message) ||
            !message.TryGetProperty("text", out var textElement))
        {
            return new TelegramUpdate(updateId, null);
        }

        var chatId = message.GetProperty("chat").GetProperty("id").GetInt64();
        var messageId = message.GetProperty("message_id").GetInt32();
        var receivedAt = DateTimeOffset.FromUnixTimeSeconds(message.GetProperty("date").GetInt64());
        var hasSender = message.TryGetProperty("from", out var from);
        long? senderUserId = hasSender && from.TryGetProperty("id", out var senderId)
            ? senderId.GetInt64()
            : null;
        var profileName = hasSender ? ProfileName(from) : null;

        return new TelegramUpdate(
            updateId,
            new TelegramIncomingMessage(
                chatId,
                senderUserId,
                messageId,
                textElement.GetString() ?? string.Empty,
                profileName,
                receivedAt));
    }

    private static string? ProfileName(JsonElement from)
    {
        var firstName = from.TryGetProperty("first_name", out var first) ? first.GetString() : null;
        var lastName = from.TryGetProperty("last_name", out var last) ? last.GetString() : null;
        var fullName = string.Join(' ', new[] { firstName, lastName }.Where(value => !string.IsNullOrWhiteSpace(value)));
        return string.IsNullOrWhiteSpace(fullName) ? null : fullName;
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        using var document = await ReadSuccessAsync(response, cancellationToken);
    }

    private static async Task<JsonDocument> ReadSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (!response.IsSuccessStatusCode ||
            !document.RootElement.TryGetProperty("ok", out var ok) ||
            !ok.GetBoolean())
        {
            document.Dispose();
            throw new InvalidOperationException(
                $"Telegram devolvió HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
        }

        return document;
    }
}
