namespace Akryonix.BotIa.Core.Conversations;

/// <summary>
/// Conversación entre un contacto y el negocio (tabla <c>conversations</c>).
/// <para>
/// Es inmutable: cada cambio de estado devuelve una nueva instancia.
/// Transiciones permitidas: bot → human, human → bot, bot/human → closed.
/// <c>closed</c> es final; si el cliente vuelve a escribir se crea una conversación nueva.
/// </para>
/// </summary>
public sealed record Conversation
{
    public required Guid Id { get; init; }

    public required Guid TenantId { get; init; }

    public required Guid ChannelId { get; init; }

    public required Guid ContactId { get; init; }

    /// <summary>Bot que atiende la conversación (<c>bot_config_id</c>).</summary>
    public Guid? BotConfigId { get; init; }

    /// <summary>Asesor asignado mientras la conversación está en <see cref="ConversationStatus.Human"/>.</summary>
    public Guid? AssignedUserId { get; init; }

    public ConversationStatus Status { get; init; } = ConversationStatus.Bot;

    /// <summary>Conversación de prueba desde el panel: no genera leads ni cuenta como consumo.</summary>
    public bool IsTest { get; init; }

    /// <summary>Último mensaje recibido del cliente.</summary>
    public DateTimeOffset? LastInboundAt { get; init; }

    /// <summary>Último mensaje de la conversación, entrante o saliente.</summary>
    public DateTimeOffset? LastMessageAt { get; init; }

    public bool IsOpen => Status != ConversationStatus.Closed;

    /// <summary>El bot solo responde cuando la conversación está en estado <c>bot</c>.</summary>
    public bool BotCanRespond => Status == ConversationStatus.Bot;

    public bool GeneratesLeads => !IsTest;

    public bool CountsTowardUsage => !IsTest;

    /// <summary>
    /// Inicia una conversación en estado <c>bot</c> a partir del primer mensaje del cliente.
    /// </summary>
    public static Conversation StartFromInbound(
        Guid id,
        Guid tenantId,
        Guid channelId,
        Guid contactId,
        Guid? botConfigId,
        bool isTest,
        DateTimeOffset receivedAt) => new()
    {
        Id = id,
        TenantId = tenantId,
        ChannelId = channelId,
        ContactId = contactId,
        BotConfigId = botConfigId,
        IsTest = isTest,
        Status = ConversationStatus.Bot,
        LastInboundAt = receivedAt,
        LastMessageAt = receivedAt,
    };

    /// <summary>
    /// Registra un mensaje del cliente. Las fechas nunca retroceden, aunque los mensajes
    /// lleguen fuera de orden.
    /// </summary>
    public Conversation RegisterInbound(DateTimeOffset receivedAt)
    {
        EnsureOpen("registrar un mensaje entrante");

        return this with
        {
            LastInboundAt = Latest(LastInboundAt, receivedAt),
            LastMessageAt = Latest(LastMessageAt, receivedAt),
        };
    }

    /// <summary>Registra un mensaje enviado por el bot o por un asesor.</summary>
    public Conversation RegisterOutbound(DateTimeOffset sentAt)
    {
        EnsureOpen("registrar un mensaje saliente");

        return this with { LastMessageAt = Latest(LastMessageAt, sentAt) };
    }

    /// <summary>Pasa la conversación a un asesor (bot → human).</summary>
    public Conversation HandOffToHuman(Guid? assignedUserId)
    {
        if (Status != ConversationStatus.Bot)
        {
            throw new InvalidConversationTransitionException(
                $"Solo se puede pasar a un asesor una conversación en estado bot (estado actual: {Status}).");
        }

        return this with { Status = ConversationStatus.Human, AssignedUserId = assignedUserId };
    }

    /// <summary>Devuelve la conversación al bot (human → bot) y quita el asesor asignado.</summary>
    public Conversation ReturnToBot()
    {
        if (Status != ConversationStatus.Human)
        {
            throw new InvalidConversationTransitionException(
                $"Solo se puede devolver al bot una conversación en estado human (estado actual: {Status}).");
        }

        return this with { Status = ConversationStatus.Bot, AssignedUserId = null };
    }

    /// <summary>Cierra la conversación (bot/human → closed). Es un estado final.</summary>
    public Conversation Close()
    {
        EnsureOpen("cerrar");

        return this with { Status = ConversationStatus.Closed };
    }

    /// <summary>Evalúa la ventana de 24 horas de WhatsApp en el instante dado.</summary>
    public CustomerServiceWindowStatus GetCustomerServiceWindow(DateTimeOffset now) =>
        CustomerServiceWindow.Evaluate(LastInboundAt, now);

    private void EnsureOpen(string action)
    {
        if (!IsOpen)
        {
            throw new InvalidConversationTransitionException(
                $"No se puede {action}: la conversación está cerrada.");
        }
    }

    private static DateTimeOffset Latest(DateTimeOffset? current, DateTimeOffset candidate) =>
        current is { } value && value > candidate ? value : candidate;
}
