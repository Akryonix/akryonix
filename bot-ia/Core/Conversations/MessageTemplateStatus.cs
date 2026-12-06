namespace Akryonix.BotIa.Core.Conversations;

/// <summary>
/// Estado de una plantilla de WhatsApp en Meta (columna <c>message_templates.meta_status</c>).
/// Los valores coinciden con el CHECK <c>ck_message_templates_meta_status</c>.
/// </summary>
public enum MessageTemplateStatus
{
    Draft,
    Pending,
    Approved,
    Rejected,
    Paused,
    Disabled
}
