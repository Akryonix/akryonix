using System.Security.Cryptography;
using System.Text;

namespace Akryonix.BotIa.Api.Webhooks;

/// <summary>Resultado de autenticar un webhook de Telegram.</summary>
public enum TelegramWebhookAuthResult
{
    Authorized,

    /// <summary>El webhook está deshabilitado o la cuenta no tiene formato válido.</summary>
    NotAvailable,

    /// <summary>Secreto ausente, inválido, ambiguo o sin configuración para la cuenta.</summary>
    Unauthorized,
}

/// <summary>
/// Autentica webhooks de Telegram con el secreto propio de cada cuenta externa.
/// <para>
/// Configuración (user-secrets o variables de entorno; nunca en <c>appsettings.json</c>):
/// <c>Telegram:Webhook:Enabled</c> (<c>false</c> por defecto) y
/// <c>Telegram:Webhook:Secrets:{externalAccountId}</c>
/// (variable <c>Telegram__Webhook__Secrets__{externalAccountId}</c>). Sin secreto para la cuenta,
/// la solicitud se rechaza: no existe un secreto global.
/// </para>
/// </summary>
public sealed class TelegramWebhookAuthenticator(IConfiguration configuration)
{
    public const string HeaderName = "X-Telegram-Bot-Api-Secret-Token";

    /// <summary>Longitud máxima de la cuenta externa (<c>channels.external_account_id</c>).</summary>
    private const int MaxAccountIdLength = 150;

    /// <summary>Verifica el encabezado contra el secreto configurado para la cuenta.</summary>
    public TelegramWebhookAuthResult Authenticate(string externalAccountId, IHeaderDictionary headers)
    {
        if (!bool.TryParse(configuration["Telegram:Webhook:Enabled"], out var enabled) ||
            !enabled ||
            !IsValidAccountId(externalAccountId))
        {
            return TelegramWebhookAuthResult.NotAvailable;
        }

        // La cuenta ya es segura como clave de configuración (sin ':' ni otros separadores).
        var expected = configuration[$"Telegram:Webhook:Secrets:{externalAccountId}"];
        var received = headers[HeaderName];

        // Una sola cabecera, no vacía; varias cabeceras son ambiguas.
        if (string.IsNullOrWhiteSpace(expected) || received.Count != 1 || string.IsNullOrEmpty(received[0]))
        {
            return TelegramWebhookAuthResult.Unauthorized;
        }

        // Se comparan hashes de longitud fija para no filtrar la longitud del secreto.
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var receivedHash = SHA256.HashData(Encoding.UTF8.GetBytes(received[0]!));
        return CryptographicOperations.FixedTimeEquals(expectedHash, receivedHash)
            ? TelegramWebhookAuthResult.Authorized
            : TelegramWebhookAuthResult.Unauthorized;
    }

    private static bool IsValidAccountId(string value) =>
        value.Length is > 0 and <= MaxAccountIdLength &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');
}
