namespace Akryonix.BotIa.Core.Conversations;

/// <summary>
/// Reglas sobre el estado de las plantillas.
/// </summary>
public static class MessageTemplateStatusExtensions
{
    /// <summary>Solo las plantillas aprobadas por Meta se pueden enviar.</summary>
    public static bool CanBeSent(this MessageTemplateStatus status) =>
        status == MessageTemplateStatus.Approved;
}
