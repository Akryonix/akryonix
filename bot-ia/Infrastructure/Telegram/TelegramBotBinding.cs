namespace Akryonix.BotIa.Infrastructure.Telegram;

/// <summary>
/// Vínculo configurado entre una cuenta exacta de Telegram (tenant, canal y cuenta externa) y el token
/// de su bot. El token es secreto: nunca se imprime en <see cref="ToString"/>, logs ni excepciones.
/// </summary>
public sealed record TelegramBotBinding(Guid TenantId, Guid ChannelId, string ExternalAccountId, string BotToken)
{
    /// <summary>Longitud máxima de la cuenta externa (<c>channels.external_account_id</c>).</summary>
    public const int MaxAccountIdLength = 150;

    private const int MaxTokenLength = 256;

    /// <summary>Indica si el vínculo tiene todos sus campos en formato válido.</summary>
    public bool IsValid =>
        TenantId != Guid.Empty &&
        ChannelId != Guid.Empty &&
        IsValidAccountId(ExternalAccountId) &&
        IsValidToken(BotToken);

    /// <summary>La cuenta es un identificador ASCII simple, igual que en el webhook.</summary>
    public static bool IsValidAccountId(string? value) =>
        value is { Length: > 0 and <= MaxAccountIdLength } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

    /// <summary>Formato de BotFather: <c>&lt;dígitos&gt;:&lt;carácter ASCII seguro&gt;</c>; evita URLs malformadas.</summary>
    public static bool IsValidToken(string? value)
    {
        if (value is not { Length: > 2 and <= MaxTokenLength })
        {
            return false;
        }

        var separator = value.IndexOf(':');
        return separator > 0 &&
               separator < value.Length - 1 &&
               value[..separator].All(char.IsAsciiDigit) &&
               value[(separator + 1)..].All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');
    }

    /// <summary>Representación sin el token.</summary>
    public override string ToString() => $"TelegramBotBinding {{ TenantId = {TenantId}, ChannelId = {ChannelId} }}";
}
