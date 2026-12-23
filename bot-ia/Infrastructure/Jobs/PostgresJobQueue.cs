using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Akryonix.BotIa.Infrastructure.Jobs;

/// <summary>
/// Implementación de <see cref="IJobQueue"/> sobre la tabla <c>jobs</c> (producto <c>bot_ia</c>).
/// <para>
/// Reclamar usa <c>claim_next_job</c> (SECURITY DEFINER, <c>FOR UPDATE SKIP LOCKED</c>): es una
/// operación interna entre tenants para workers de confianza. Encolar y completar corren en
/// <see cref="TenantTransaction"/> con RLS y filtro explícito por tenant.
/// </para>
/// </summary>
public sealed class PostgresJobQueue(NpgsqlDataSource dataSource) : IJobQueue
{
    public const string ProductCode = "bot_ia";

    private const string Insert = """
        INSERT INTO jobs (tenant_id, product_code, job_type, payload, available_at)
        VALUES (@tenant_id, @product_code, @job_type, @payload, @available_at)
        RETURNING id
        """;

    private const string Claim = """
        SELECT id, tenant_id, job_type, payload::text AS payload, attempts, max_attempts, locked_at
        FROM claim_next_job(@product_code)
        """;

    // Reclamación restringida: el filtro por producto, tipo y tenant ocurre en PostgreSQL antes de reclamar.
    private const string ClaimRestricted = """
        SELECT id, tenant_id, job_type, payload::text AS payload, attempts, max_attempts, locked_at
        FROM claim_next_job_restricted(@product_code, @job_types, @tenant_ids)
        """;

    // La reclamación se identifica por intento y locked_at: un claim viejo no completa un job reclamado de nuevo.
    private const string Complete = """
        UPDATE jobs
        SET status = 'completed', locked_at = NULL
        WHERE tenant_id = @tenant_id
          AND id = @id
          AND product_code = @product_code
          AND status = 'processing'
          AND attempts = @attempts
          AND locked_at = @locked_at
        """;

    /// <summary>Motivo fijo y sin datos del job cuando un worker reporta un fallo.</summary>
    public const string FailureReason = "El worker reportó un fallo al procesar el job.";

    /// <summary>Motivo fijo y sin datos del job cuando se recupera un job trabado.</summary>
    public const string StaleRecoveryReason = "Job recuperado: superó el tiempo de bloqueo sin completarse.";

    // Mismo guard de propiedad que Complete. Los intentos no cambian: solo claim_next_job los incrementa.
    private const string Fail = """
        UPDATE jobs
        SET status = CASE WHEN @retry_at IS NOT NULL AND attempts < max_attempts THEN 'pending' ELSE 'failed' END,
            available_at = CASE WHEN @retry_at IS NOT NULL AND attempts < max_attempts THEN @retry_at ELSE available_at END,
            locked_at = NULL,
            last_error = @reason
        WHERE tenant_id = @tenant_id
          AND id = @id
          AND product_code = @product_code
          AND status = 'processing'
          AND attempts = @attempts
          AND locked_at = @locked_at
        """;

    // Solo jobs de este tenant y producto; no usa release_stale_jobs, que es global.
    private const string RecoverStale = """
        UPDATE jobs
        SET status = CASE WHEN attempts < max_attempts THEN 'pending' ELSE 'failed' END,
            available_at = CASE WHEN attempts < max_attempts THEN @retry_at ELSE available_at END,
            locked_at = NULL,
            last_error = @reason
        WHERE tenant_id = @tenant_id
          AND product_code = @product_code
          AND status = 'processing'
          AND locked_at < @stale_before
        """;

    // Igual que RecoverStale pero limitado a tipos de job explícitos.
    private const string RecoverStaleByType = """
        UPDATE jobs
        SET status = CASE WHEN attempts < max_attempts THEN 'pending' ELSE 'failed' END,
            available_at = CASE WHEN attempts < max_attempts THEN @retry_at ELSE available_at END,
            locked_at = NULL,
            last_error = @reason
        WHERE tenant_id = @tenant_id
          AND product_code = @product_code
          AND job_type = ANY (@job_types)
          AND status = 'processing'
          AND locked_at < @stale_before
        """;

    public async Task<Guid> EnqueueAsync(NewJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);

        await using var scope = await TenantTransaction.BeginAsync(dataSource, job.TenantId, cancellationToken);
        var id = await EnqueueAsync(scope, job, cancellationToken);
        await scope.CommitAsync(cancellationToken);
        return id;
    }

    /// <summary>
    /// Inserta el job pendiente dentro de una transacción existente, sin confirmarla: así puede
    /// ser atómico con otras escrituras. La transacción debe ser del mismo tenant del job.
    /// </summary>
    public static async Task<Guid> EnqueueAsync(TenantTransaction scope, NewJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(job);

        await using var command = scope.CreateCommand(Insert);
        command.Parameters.AddWithValue("tenant_id", job.TenantId);
        command.Parameters.AddWithValue("product_code", ProductCode);
        command.Parameters.AddWithValue("job_type", JobTypeMapper.ToDatabase(job.Type));
        command.Parameters.Add(new NpgsqlParameter("payload", NpgsqlDbType.Jsonb) { Value = job.PayloadJson });
        command.Parameters.AddWithValue("available_at", job.AvailableAt.ToUniversalTime());

        return (Guid)(await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new InvalidOperationException("La base no devolvió el id del job encolado."));
    }

    public Task<ClaimedJob?> ClaimNextAsync(CancellationToken cancellationToken) =>
        ClaimAsync(Claim, filter: null, cancellationToken);

    public Task<ClaimedJob?> ClaimNextAsync(JobClaimFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return ClaimAsync(ClaimRestricted, filter, cancellationToken);
    }

    private async Task<ClaimedJob?> ClaimAsync(string sql, JobClaimFilter? filter, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        ClaimedJob? claimed = null;
        await using (var command = new NpgsqlCommand(sql, connection, transaction))
        {
            command.Parameters.AddWithValue("product_code", ProductCode);
            if (filter is not null)
            {
                command.Parameters.Add(new NpgsqlParameter("job_types", NpgsqlDbType.Array | NpgsqlDbType.Text)
                {
                    Value = filter.Types.Select(JobTypeMapper.ToDatabase).ToArray(),
                });
                command.Parameters.Add(new NpgsqlParameter("tenant_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
                {
                    Value = filter.TenantIds.ToArray(),
                });
            }

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                claimed = ClaimedJob.Create(
                    reader.GetGuid(0),
                    reader.GetGuid(1),
                    JobTypeMapper.FromDatabase(reader.GetString(2)),
                    reader.GetString(3),
                    reader.GetInt32(4),
                    reader.GetInt32(5),
                    reader.GetFieldValue<DateTimeOffset>(6));
            }
        }

        // La reclamación queda confirmada antes de devolver el job.
        await transaction.CommitAsync(cancellationToken);
        return claimed;
    }

    public async Task<bool> CompleteAsync(ClaimedJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);

        await using var scope = await TenantTransaction.BeginAsync(dataSource, job.TenantId, cancellationToken);
        await using var command = scope.CreateCommand(Complete);
        command.Parameters.AddWithValue("tenant_id", job.TenantId);
        command.Parameters.AddWithValue("id", job.Id);
        command.Parameters.AddWithValue("product_code", ProductCode);
        command.Parameters.AddWithValue("attempts", job.Attempt);
        command.Parameters.AddWithValue("locked_at", job.LockedAt.ToUniversalTime());

        var updated = await command.ExecuteNonQueryAsync(cancellationToken);
        await scope.CommitAsync(cancellationToken);
        return updated == 1;
    }

    public async Task<bool> FailAsync(ClaimedJob job, DateTimeOffset? retryAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);

        await using var scope = await TenantTransaction.BeginAsync(dataSource, job.TenantId, cancellationToken);
        await using var command = scope.CreateCommand(Fail);
        command.Parameters.AddWithValue("tenant_id", job.TenantId);
        command.Parameters.AddWithValue("id", job.Id);
        command.Parameters.AddWithValue("product_code", ProductCode);
        command.Parameters.AddWithValue("attempts", job.Attempt);
        command.Parameters.AddWithValue("locked_at", job.LockedAt.ToUniversalTime());
        command.Parameters.Add(new NpgsqlParameter("retry_at", NpgsqlDbType.TimestampTz)
        {
            Value = retryAt is { } at ? at.ToUniversalTime() : DBNull.Value,
        });
        command.Parameters.AddWithValue("reason", FailureReason);

        var updated = await command.ExecuteNonQueryAsync(cancellationToken);
        await scope.CommitAsync(cancellationToken);
        return updated == 1;
    }

    public async Task<int> RecoverStaleJobsAsync(
        Guid tenantId,
        DateTimeOffset staleBefore,
        DateTimeOffset retryAt,
        CancellationToken cancellationToken)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, cancellationToken);
        await using var command = scope.CreateCommand(RecoverStale);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("product_code", ProductCode);
        command.Parameters.AddWithValue("stale_before", staleBefore.ToUniversalTime());
        command.Parameters.AddWithValue("retry_at", retryAt.ToUniversalTime());
        command.Parameters.AddWithValue("reason", StaleRecoveryReason);

        var recovered = await command.ExecuteNonQueryAsync(cancellationToken);
        await scope.CommitAsync(cancellationToken);
        return recovered;
    }

    public async Task<int> RecoverStaleJobsAsync(
        Guid tenantId,
        IReadOnlyCollection<JobType> types,
        DateTimeOffset staleBefore,
        DateTimeOffset retryAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(types);
        if (types.Count == 0)
        {
            throw new ArgumentException("Se requiere al menos un tipo de job.", nameof(types));
        }

        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, cancellationToken);
        await using var command = scope.CreateCommand(RecoverStaleByType);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("product_code", ProductCode);
        command.Parameters.Add(new NpgsqlParameter("job_types", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = types.Select(JobTypeMapper.ToDatabase).ToArray(),
        });
        command.Parameters.AddWithValue("stale_before", staleBefore.ToUniversalTime());
        command.Parameters.AddWithValue("retry_at", retryAt.ToUniversalTime());
        command.Parameters.AddWithValue("reason", StaleRecoveryReason);

        var recovered = await command.ExecuteNonQueryAsync(cancellationToken);
        await scope.CommitAsync(cancellationToken);
        return recovered;
    }
}
