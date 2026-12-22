using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Akryonix.BotIa.Core.Webhooks;

/// <summary>
/// Update de Telegram recibido por webhook, validado. El hash SHA-256 se calcula sobre los bytes
/// originales del cuerpo. Nunca se toma el tenant ni el canal del JSON.
/// </summary>
public sealed record TelegramWebhookUpdate
{
    /// <summary>Tamaño máximo aceptado del cuerpo: 1 MiB.</summary>
    public const int MaxBodyBytes = 1024 * 1024;

    private TelegramWebhookUpdate()
    {
    }

    public required long UpdateId { get; init; }

    /// <summary>JSON original del cuerpo. No debe escribirse en logs.</summary>
    public required string PayloadJson { get; init; }

    /// <summary>SHA-256 en hexadecimal minúsculas (64 caracteres) del cuerpo original.</summary>
    public required string PayloadHash { get; init; }

    /// <summary>Valida el cuerpo recibido y lo convierte en un update.</summary>
    public static TelegramWebhookUpdate Parse(ReadOnlyMemory<byte> body)
    {
        if (body.IsEmpty)
        {
            throw new WebhookValidationException("El cuerpo del webhook es obligatorio.");
        }

        if (body.Length > MaxBodyBytes)
        {
            throw new WebhookValidationException("El cuerpo del webhook supera el tamaño máximo permitido.");
        }

        long updateId;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new WebhookValidationException("El cuerpo del webhook debe ser un objeto JSON.");
            }

            if (!document.RootElement.TryGetProperty("update_id", out var property) ||
                property.ValueKind != JsonValueKind.Number ||
                !property.TryGetInt64(out updateId) ||
                updateId < 0)
            {
                throw new WebhookValidationException("El update_id del webhook es obligatorio y debe ser un entero válido.");
            }
        }
        catch (JsonException)
        {
            throw new WebhookValidationException("El cuerpo del webhook no es JSON válido.");
        }

        return new TelegramWebhookUpdate
        {
            UpdateId = updateId,
            PayloadJson = Encoding.UTF8.GetString(body.Span),
            PayloadHash = Convert.ToHexStringLower(SHA256.HashData(body.Span)),
        };
    }

    // Excluye el payload de ToString() para que no llegue a los logs.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"UpdateId = {UpdateId}, PayloadHash = {PayloadHash}");
        return true;
    }
}
