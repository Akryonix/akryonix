namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>Qué debe hacerse con un mensaje entrante ya guardado.</summary>
public enum InboundReplyAction
{
    /// <summary>El tenant no tiene bot activo: no se responde.</summary>
    NoActiveBot,

    /// <summary>La conversación la atiende un humano (o está cerrada): el bot no responde.</summary>
    NoReply,

    /// <summary>Fuera de horario en modo completo: se responde solo con el mensaje de fuera de horario.</summary>
    SendOutOfHoursMessage,

    /// <summary>Se responde con IA.</summary>
    GenerateReply,
}

/// <summary>Decisión de <see cref="InboundReplyPlanner"/>.</summary>
/// <param name="Action">Acción a ejecutar.</param>
/// <param name="OutOfHoursMessage">Texto de fuera de horario, solo con <see cref="InboundReplyAction.SendOutOfHoursMessage"/>.</param>
/// <param name="HandoffAllowed">Si el horario actual permite el traspaso a un humano.</param>
public sealed record InboundReplyDecision(
    InboundReplyAction Action,
    string? OutOfHoursMessage = null,
    bool HandoffAllowed = false);
