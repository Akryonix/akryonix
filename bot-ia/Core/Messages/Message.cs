using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Core.Messages;

/// <summary>
/// Mensaje de una conversación (tabla <c>messages</c>). Inmutable.
/// Los tokens y el costo de IA solo aplican a las respuestas del bot; el costo va en
/// micro-dólares (1 USD = 1 000 000), nunca en punto flotante (AGENTS.md §6.2).
/// </summary>
public sealed record Message
{
    public required Guid Id { get; init; }

    public required Guid TenantId { get; init; }

    public required Guid ConversationId { get; init; }

    public required MessageDirection Direction { get; init; }

    public required MessageSenderType SenderType { get; init; }

    public MessageType Type { get; init; } = MessageType.Text;

    public string? Content { get; init; }

    public string? MediaUrl { get; init; }

    /// <summary>Id del mensaje en el canal (WhatsApp). Sirve para descartar duplicados.</summary>
    public string? ExternalMessageId { get; init; }

    public required MessageStatus Status { get; init; }

    public int InputTokens { get; init; }

    public int OutputTokens { get; init; }

    public long EstimatedCostMicros { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Mensaje de texto escrito por el cliente.</summary>
    public static Message InboundText(
        Guid id,
        Guid tenantId,
        Guid conversationId,
        string text,
        string? externalMessageId,
        DateTimeOffset receivedAt)
    {
        ArgumentNullException.ThrowIfNull(text);

        return new Message
        {
            Id = id,
            TenantId = tenantId,
            ConversationId = conversationId,
            Direction = MessageDirection.Inbound,
            SenderType = MessageSenderType.Contact,
            Content = text,
            ExternalMessageId = externalMessageId,
            Status = MessageStatus.Received,
            CreatedAt = receivedAt,
        };
    }

    /// <summary>
    /// Mensaje de texto enviado al cliente.
    /// Con <paramref name="llmResponse"/> registra los tokens que consumió la IA.
    /// </summary>
    public static Message OutboundText(
        Guid id,
        Guid tenantId,
        Guid conversationId,
        MessageSenderType senderType,
        string text,
        DateTimeOffset sentAt,
        LlmResponse? llmResponse = null) =>
        Outbound(id, tenantId, conversationId, senderType, text, sentAt, llmResponse, MessageStatus.Sent);

    /// <summary>
    /// Respuesta generada y persistida, pendiente de envío (estado <c>queued</c>). Todavía no se
    /// entregó al cliente: no debe tratarse como un mensaje que el cliente ya recibió.
    /// </summary>
    public static Message QueuedOutboundText(
        Guid id,
        Guid tenantId,
        Guid conversationId,
        MessageSenderType senderType,
        string text,
        DateTimeOffset queuedAt,
        LlmResponse? llmResponse = null) =>
        Outbound(id, tenantId, conversationId, senderType, text, queuedAt, llmResponse, MessageStatus.Queued);

    private static Message Outbound(
        Guid id,
        Guid tenantId,
        Guid conversationId,
        MessageSenderType senderType,
        string text,
        DateTimeOffset createdAt,
        LlmResponse? llmResponse,
        MessageStatus status)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (senderType == MessageSenderType.Contact)
        {
            throw new ArgumentException("Un mensaje saliente no puede tener como remitente al cliente.", nameof(senderType));
        }

        if (llmResponse is { InputTokens: < 0 } or { OutputTokens: < 0 })
        {
            throw new ArgumentException("Los tokens no pueden ser negativos.", nameof(llmResponse));
        }

        return new Message
        {
            Id = id,
            TenantId = tenantId,
            ConversationId = conversationId,
            Direction = MessageDirection.Outbound,
            SenderType = senderType,
            Content = text,
            Status = status,
            InputTokens = llmResponse?.InputTokens ?? 0,
            OutputTokens = llmResponse?.OutputTokens ?? 0,
            CreatedAt = createdAt,
        };
    }
}
