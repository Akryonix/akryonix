namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Solicitud de envío de texto a Telegram asociada a un canal y credenciales exactos.
/// Redacta el token y el contenido en <see cref="ToString"/>.
/// </summary>
public sealed record TelegramSendRequest
{
    public TelegramSendRequest(TelegramChannelAccount account, string botToken, long chatId, string text)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentException.ThrowIfNullOrWhiteSpace(botToken);
        ArgumentNullException.ThrowIfNull(text);

        Account = account;
        BotToken = botToken;
        ChatId = chatId;
        Text = text;
    }

    public TelegramChannelAccount Account { get; }

    public string BotToken { get; }

    public long ChatId { get; }

    public string Text { get; }

    public override string ToString() =>
        $"TelegramSendRequest {{ TenantId = {Account.TenantId}, ChannelId = {Account.ChannelId}, ChatId = {ChatId}, BotToken = [REDACTED], Text = [REDACTED] }}";
}
