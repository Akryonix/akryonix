namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>
/// Qué pasó al procesar un mensaje entrante.
/// </summary>
public enum InboundProcessingOutcome
{
    /// <summary>El mensaje ya se había procesado (mismo id externo): se descarta sin responder.</summary>
    Duplicate,

    /// <summary>El tenant no tiene un bot activo para el canal ni uno por defecto: no se responde.</summary>
    NoActiveBot,

    /// <summary>La conversación está en estado <c>human</c>: el bot no responde.</summary>
    HumanAttending,

    /// <summary>Fuera de horario en modo <c>full</c>: se envió el mensaje de fuera de horario.</summary>
    OutOfHoursMessageSent,

    /// <summary>La ventana de 24 horas está cerrada: no se puede enviar un mensaje libre.</summary>
    WindowClosed,

    /// <summary>El bot respondió con IA.</summary>
    Replied
}
