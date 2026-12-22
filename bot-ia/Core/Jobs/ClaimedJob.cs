using System.Text;

namespace Akryonix.BotIa.Core.Jobs;

/// <summary>
/// Job reclamado por un worker. <see cref="Attempt"/> y <see cref="LockedAt"/> identifican la
/// reclamación: solo con ellos se puede completar el job.
/// </summary>
public sealed record ClaimedJob
{
    private ClaimedJob()
    {
    }

    public required Guid Id { get; init; }

    public required Guid TenantId { get; init; }

    public required JobType Type { get; init; }

    /// <summary>Objeto JSON con los datos del job. No debe escribirse en logs.</summary>
    public required string PayloadJson { get; init; }

    /// <summary>Número de intento de esta reclamación (empieza en 1).</summary>
    public required int Attempt { get; init; }

    public required int MaxAttempts { get; init; }

    /// <summary>Instante exacto en que la base registró la reclamación.</summary>
    public required DateTimeOffset LockedAt { get; init; }

    /// <summary>Crea un job reclamado validado.</summary>
    public static ClaimedJob Create(
        Guid id,
        Guid tenantId,
        JobType type,
        string payloadJson,
        int attempt,
        int maxAttempts,
        DateTimeOffset lockedAt)
    {
        if (id == Guid.Empty)
        {
            throw new JobValidationException("El id del job es obligatorio.");
        }

        if (tenantId == Guid.Empty)
        {
            throw new JobValidationException("El tenant del job es obligatorio.");
        }

        if (!Enum.IsDefined(type))
        {
            throw new JobValidationException($"El tipo de job '{type}' no es válido.");
        }

        JobPayload.Validate(payloadJson);

        if (attempt < 1 || maxAttempts < attempt)
        {
            throw new JobValidationException("Los intentos del job reclamado no son coherentes.");
        }

        return new ClaimedJob
        {
            Id = id,
            TenantId = tenantId,
            Type = type,
            PayloadJson = payloadJson,
            Attempt = attempt,
            MaxAttempts = maxAttempts,
            LockedAt = lockedAt,
        };
    }

    // Excluye el payload de ToString() para que no llegue a los logs.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Id = {Id}, TenantId = {TenantId}, Type = {Type}, Attempt = {Attempt}/{MaxAttempts}");
        return true;
    }
}
