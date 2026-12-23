namespace Akryonix.BotIa.Core.Messages;

/// <summary>
/// Resultado inmutable y validado de un intento de envío por Telegram.
/// Nunca almacena tokens, contenido del mensaje ni texto crudo del proveedor.
/// </summary>
public sealed record OutboundDeliveryResult
{
    private OutboundDeliveryResult(
        OutboundDeliveryOutcome outcome,
        long? providerMessageId,
        string? reasonCode,
        int? providerErrorCode,
        TimeSpan? retryAfter)
    {
        Outcome = outcome;
        ProviderMessageId = providerMessageId;
        ReasonCode = reasonCode;
        ProviderErrorCode = providerErrorCode;
        RetryAfter = retryAfter;
    }

    public OutboundDeliveryOutcome Outcome { get; }

    /// <summary>Identificador asignado por Telegram; solo existe en <see cref="OutboundDeliveryOutcome.Sent"/>.</summary>
    public long? ProviderMessageId { get; }

    /// <summary>Código fijo de motivo; existe cuando el resultado no es <see cref="OutboundDeliveryOutcome.Sent"/>.</summary>
    public string? ReasonCode { get; }

    /// <summary>Código numérico de error reportado por el proveedor, si estuvo disponible.</summary>
    public int? ProviderErrorCode { get; }

    /// <summary>Espera sugerida por el proveedor cuando el rechazo es reintentable.</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>Telegram confirmó la aceptación del mensaje con su identificador.</summary>
    public static OutboundDeliveryResult ConfirmedSent(long providerMessageId)
    {
        if (providerMessageId < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(providerMessageId),
                "El identificador de mensaje del proveedor no puede ser negativo.");
        }

        return new OutboundDeliveryResult(
            OutboundDeliveryOutcome.Sent,
            providerMessageId,
            reasonCode: null,
            providerErrorCode: null,
            retryAfter: null);
    }

    /// <summary>El proveedor estableció explícitamente la no entrega y permite reintento.</summary>
    public static OutboundDeliveryResult Retryable(
        string reasonCode,
        int? providerErrorCode = null,
        TimeSpan? retryAfter = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        if (retryAfter is { } delay && delay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(retryAfter), "La espera de reintento no puede ser negativa.");
        }

        return new OutboundDeliveryResult(
            OutboundDeliveryOutcome.RetryableFailure,
            providerMessageId: null,
            reasonCode,
            providerErrorCode,
            retryAfter);
    }

    /// <summary>El envío falló de forma definitiva y no debe reintentarse.</summary>
    public static OutboundDeliveryResult Permanent(string reasonCode, int? providerErrorCode = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);

        return new OutboundDeliveryResult(
            OutboundDeliveryOutcome.PermanentFailure,
            providerMessageId: null,
            reasonCode,
            providerErrorCode,
            retryAfter: null);
    }

    /// <summary>El resultado no confirma aceptación ni no entrega; no debe reintentarse automáticamente.</summary>
    public static OutboundDeliveryResult Ambiguous(string reasonCode, int? providerErrorCode = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);

        return new OutboundDeliveryResult(
            OutboundDeliveryOutcome.Uncertain,
            providerMessageId: null,
            reasonCode,
            providerErrorCode,
            retryAfter: null);
    }
}
