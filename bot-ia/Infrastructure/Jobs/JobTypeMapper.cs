using Akryonix.BotIa.Core.Jobs;

namespace Akryonix.BotIa.Infrastructure.Jobs;

/// <summary>Convierte <see cref="JobType"/> a los valores de <c>jobs.job_type</c> y viceversa.</summary>
public static class JobTypeMapper
{
    public static string ToDatabase(JobType type) => type switch
    {
        JobType.ProcessWebhookEvent => "process_webhook_event",
        JobType.ProcessInboundMessage => "process_inbound_message",
        JobType.SendOutboundMessage => "send_outbound_message",
        JobType.ProcessKnowledgeDocument => "process_knowledge_document",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Tipo de job desconocido."),
    };

    public static JobType FromDatabase(string value) => value switch
    {
        "process_webhook_event" => JobType.ProcessWebhookEvent,
        "process_inbound_message" => JobType.ProcessInboundMessage,
        "send_outbound_message" => JobType.SendOutboundMessage,
        "process_knowledge_document" => JobType.ProcessKnowledgeDocument,
        _ => throw new InvalidOperationException($"La base devolvió un tipo de job desconocido: '{value}'."),
    };
}
