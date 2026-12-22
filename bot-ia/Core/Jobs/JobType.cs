namespace Akryonix.BotIa.Core.Jobs;

/// <summary>
/// Tipos de job admitidos por la cola (CHECK <c>ck_jobs_job_type</c>). Este enum solo los nombra:
/// la ejecución de cada tipo no forma parte de la cola.
/// </summary>
public enum JobType
{
    ProcessWebhookEvent,
    ProcessInboundMessage,
    SendOutboundMessage,
    ProcessKnowledgeDocument,
}
