namespace Akryonix.BotIa.Core.Conversations;

/// <summary>
/// Resultado de evaluar la ventana de 24 horas de una conversación.
/// </summary>
/// <param name="IsOpen">Si se pueden enviar mensajes libres.</param>
/// <param name="ExpiresAt">
/// Instante en que se cierra la ventana (UTC). <c>null</c> si el cliente nunca escribió.
/// </param>
public sealed record CustomerServiceWindowStatus(bool IsOpen, DateTimeOffset? ExpiresAt)
{
    /// <summary>Tipo de mensaje que se puede enviar según el estado de la ventana.</summary>
    public OutboundMessageType AllowedMessageType =>
        IsOpen ? OutboundMessageType.FreeForm : OutboundMessageType.Template;
}
