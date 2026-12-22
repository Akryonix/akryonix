using System.Globalization;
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
/// vínculos indexados bajo <c>Telegram:Webhook:Accounts</c>, cada uno con
/// <c>ExternalAccountId</c> y <c>Secret</c>. Sin un vínculo exacto para la cuenta, la solicitud
/// se rechaza: no existe un secreto global ni compatibilidad con claves por nombre de cuenta.
/// </para>
/// </summary>
public sealed class TelegramWebhookAuthenticator(IConfiguration configuration)
{
    public const string HeaderName = "X-Telegram-Bot-Api-Secret-Token";

    private const string AccountsConfigurationPath = "Telegram:Webhook:Accounts";

    /// <summary>Longitud máxima de la cuenta externa (<c>channels.external_account_id</c>).</summary>
    private const int MaxAccountIdLength = 150;

    private const int MaxSecretLength = 256;

    /// <summary>Verifica el encabezado contra el secreto configurado para la cuenta.</summary>
    public TelegramWebhookAuthResult Authenticate(string externalAccountId, IHeaderDictionary headers)
    {
        if (!bool.TryParse(configuration["Telegram:Webhook:Enabled"], out var enabled) ||
            !enabled ||
            !IsValidAccountId(externalAccountId))
        {
            return TelegramWebhookAuthResult.NotAvailable;
        }

        if (!TryLoadAccounts(out var accounts) ||
            !accounts.TryGetValue(externalAccountId, out var expected))
        {
            return TelegramWebhookAuthResult.Unauthorized;
        }

        var received = headers[HeaderName];

        // Una sola cabecera, no vacía; varias cabeceras son ambiguas.
        if (received.Count != 1 || !IsValidSecret(received[0]))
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

    private bool TryLoadAccounts(out Dictionary<string, string> accounts)
    {
        accounts = new Dictionary<string, string>(StringComparer.Ordinal);
        var secrets = new HashSet<string>(StringComparer.Ordinal);
        var indices = new HashSet<int>();
        var bindings = configuration.GetSection(AccountsConfigurationPath).GetChildren().ToArray();

        if (bindings.Length == 0)
        {
            return false;
        }

        foreach (var binding in bindings)
        {
            if (!int.TryParse(
                    binding.Key,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var index) ||
                binding.Key != index.ToString(CultureInfo.InvariantCulture) ||
                !indices.Add(index))
            {
                return false;
            }

            var fields = binding.GetChildren().ToArray();
            if (fields.Length != 2 || fields.Any(field =>
                    !field.Key.Equals("ExternalAccountId", StringComparison.OrdinalIgnoreCase) &&
                    !field.Key.Equals("Secret", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            var accountId = binding["ExternalAccountId"];
            var secret = binding["Secret"];
            if (accountId is null ||
                secret is null ||
                !IsValidAccountId(accountId) ||
                !IsValidSecret(secret) ||
                !accounts.TryAdd(accountId, secret) ||
                !secrets.Add(secret))
            {
                return false;
            }
        }

        return indices.SetEquals(Enumerable.Range(0, bindings.Length));
    }

    private static bool IsValidAccountId(string value) =>
        value.Length is > 0 and <= MaxAccountIdLength &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

    private static bool IsValidSecret(string? value) =>
        value is not null &&
        value.Length is > 0 and <= MaxSecretLength &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');
}
