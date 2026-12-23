namespace Akryonix.BotIa.Core.Messages;

/// <summary>Estado persistente de la entrega de un mensaje saliente de Telegram.</summary>
public enum OutboundDeliveryStatus
{
    /// <summary>"pending": pendiente de reserva para envío.</summary>
    Pending,

    /// <summary>"sending": reservado para un intento en curso.</summary>
    Sending,

    /// <summary>"sent": Telegram confirmó la aceptación del mensaje.</summary>
    Sent,

    /// <summary>"failed": el envío falló definitivamente.</summary>
    Failed,

    /// <summary>"uncertain": resultado ambiguo o interrumpido; requiere conciliación.</summary>
    Uncertain,

    /// <summary>"suppressed": suprimido antes del envío por estado de conversación o canal.</summary>
    Suppressed,
}
