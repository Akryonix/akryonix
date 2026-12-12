namespace Akryonix.BotIa.Core.Messages;

/// <summary>Estado de entrega (CHECK <c>ck_messages_status</c>).</summary>
public enum MessageStatus
{
    /// <summary>"received": mensaje entrante recibido.</summary>
    Received,

    /// <summary>"queued": saliente pendiente de envío.</summary>
    Queued,

    /// <summary>"sent": saliente aceptado por el canal.</summary>
    Sent,

    /// <summary>"delivered": entregado al cliente.</summary>
    Delivered,

    /// <summary>"read": leído por el cliente.</summary>
    Read,

    /// <summary>"failed": el envío falló.</summary>
    Failed
}
