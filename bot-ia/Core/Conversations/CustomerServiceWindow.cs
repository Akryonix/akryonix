namespace Akryonix.BotIa.Core.Conversations;

/// <summary>
/// Regla de la ventana de atención de 24 horas de WhatsApp.
/// <para>
/// Después del último mensaje del cliente (<c>conversations.last_inbound_at</c>) hay 24 horas
/// para enviarle mensajes libres. Pasado ese plazo, o si el cliente nunca escribió, solo se
/// pueden enviar plantillas aprobadas por Meta (<c>message_templates</c>).
/// </para>
/// </summary>
public static class CustomerServiceWindow
{
    /// <summary>Duración de la ventana definida por WhatsApp.</summary>
    public static readonly TimeSpan Duration = TimeSpan.FromHours(24);

    /// <summary>
    /// Evalúa la ventana en el instante <paramref name="now"/>.
    /// La ventana está abierta mientras <c>now</c> sea anterior a
    /// <c>lastInboundAt + 24 h</c>: al cumplirse exactamente las 24 horas ya está cerrada.
    /// </summary>
    /// <param name="lastInboundAt">Último mensaje recibido del cliente, o <c>null</c> si nunca escribió.</param>
    /// <param name="now">Instante actual; se recibe como parámetro para poder probar la regla.</param>
    public static CustomerServiceWindowStatus Evaluate(DateTimeOffset? lastInboundAt, DateTimeOffset now)
    {
        if (lastInboundAt is null)
        {
            return new CustomerServiceWindowStatus(IsOpen: false, ExpiresAt: null);
        }

        var expiresAt = lastInboundAt.Value.ToUniversalTime() + Duration;

        return new CustomerServiceWindowStatus(IsOpen: now < expiresAt, ExpiresAt: expiresAt);
    }
}
