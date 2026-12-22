using System.Text;

namespace Akryonix.BotIa.Core.Jobs;

/// <summary>
/// Job por encolar para el producto <c>bot_ia</c>. Se crea siempre pendiente; la base asigna el id,
/// los intentos máximos y las fechas de auditoría.
/// </summary>
public sealed record NewJob
{
    private NewJob()
    {
    }

    public required Guid TenantId { get; init; }

    public required JobType Type { get; init; }

    /// <summary>Objeto JSON con los datos del job. No debe escribirse en logs.</summary>
    public required string PayloadJson { get; init; }

    /// <summary>Instante desde el cual el job puede reclamarse.</summary>
    public required DateTimeOffset AvailableAt { get; init; }

    /// <summary>Crea un job validado.</summary>
    public static NewJob Create(Guid tenantId, JobType type, string payloadJson, DateTimeOffset availableAt)
    {
        if (tenantId == Guid.Empty)
        {
            throw new JobValidationException("El tenant del job es obligatorio.");
        }

        if (!Enum.IsDefined(type))
        {
            throw new JobValidationException($"El tipo de job '{type}' no es válido.");
        }

        JobPayload.Validate(payloadJson);

        return new NewJob
        {
            TenantId = tenantId,
            Type = type,
            PayloadJson = payloadJson,
            AvailableAt = availableAt,
        };
    }

    // Excluye el payload de ToString() para que no llegue a los logs.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"TenantId = {TenantId}, Type = {Type}, AvailableAt = {AvailableAt:O}");
        return true;
    }
}
