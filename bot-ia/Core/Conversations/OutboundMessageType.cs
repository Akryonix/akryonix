namespace Akryonix.BotIa.Core.Conversations;

/// <summary>
/// Tipo de mensaje saliente que WhatsApp permite enviar en un momento dado.
/// </summary>
public enum OutboundMessageType
{
    /// <summary>Mensaje libre (texto generado por el bot o por un humano). Solo dentro de la ventana de 24 h.</summary>
    FreeForm,

    /// <summary>Plantilla aprobada por Meta. Obligatoria fuera de la ventana de 24 h.</summary>
    Template
}
