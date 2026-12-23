using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Infrastructure.Jobs;
using Akryonix.BotIa.Infrastructure.Persistence;
using Akryonix.BotIa.Infrastructure.Tests.Database;
using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Tests.Jobs;

/// <summary>
/// Pruebas de integración de la cola de jobs contra la base local de Docker.
/// <para>
/// <c>claim_next_job</c> es global (entre tenants), así que antes de cada prueba se verifica que la
/// cola no tenga jobs elegibles ajenos. La verificación reclama dentro de una transacción que se
/// revierte (la función es SECURITY DEFINER, no depende del RLS) y no modifica nada. Si hay jobs
/// ajenos la prueba falla: nunca se tocan jobs que no creó la prueba. Cada prueba borra solo los
/// jobs que creó.
/// </para>
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public partial class PostgresJobQueueTests(DatabaseFixture database) : IAsyncLifetime
{
    private static readonly Guid TenantId = SeedData.QuitoTenantId;
    private static readonly Guid OtherTenantId = SeedData.CaracasTenantId;

    private readonly List<(Guid TenantId, Guid Id)> _created = [];

    private PostgresJobQueue CreateQueue() => new(database.DataSource);

    // Mismo candado que usan las pruebas de extremo a extremo de Api.Tests (762000001): mientras ellas
    // corren, hay jobs elegibles propios en la cola global y esta clase debe esperar su turno.
    private const long QueueLockKey = 762_000_001;

    private NpgsqlConnection? lockConnection;

    public async Task InitializeAsync()
    {
        lockConnection = await database.DataSource.OpenConnectionAsync();
        await using (var command = new NpgsqlCommand("SELECT pg_advisory_lock(@key)", lockConnection))
        {
            command.Parameters.AddWithValue("key", QueueLockKey);
            await command.ExecuteNonQueryAsync();
        }

        await EnsureIsolatedQueueAsync();
    }

    public async Task DisposeAsync()
    {
        foreach (var (tenantId, id) in _created)
        {
            await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
            await using var command = scope.CreateCommand("DELETE FROM jobs WHERE tenant_id = @t AND id = @id");
            command.Parameters.AddWithValue("t", tenantId);
            command.Parameters.AddWithValue("id", id);
            await command.ExecuteNonQueryAsync();
            await scope.CommitAsync(CancellationToken.None);
        }

        if (lockConnection is not null)
        {
            await using (var unlock = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", lockConnection))
            {
                unlock.Parameters.AddWithValue("key", QueueLockKey);
                await unlock.ExecuteNonQueryAsync();
            }

            await lockConnection.DisposeAsync();
        }
    }

    /// <summary>Falla si existe algún job elegible ajeno; reclama y revierte, sin modificar datos.</summary>
    private async Task EnsureIsolatedQueueAsync()
    {
        await using var connection = await database.DataSource.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT id FROM claim_next_job(@product)", connection, transaction);
        command.Parameters.AddWithValue("product", PostgresJobQueue.ProductCode);
        var foreign = await command.ExecuteScalarAsync();
        await transaction.RollbackAsync();

        if (foreign is not null)
        {
            throw new InvalidOperationException(
                "La cola global de bot_ia tiene jobs elegibles ajenos a la prueba; las pruebas de reclamo " +
                "requieren una cola aislada. No se modificó ningún job.");
        }
    }

    private async Task<Guid> EnqueueAsync(
        TimeSpan? availableIn = null,
        Guid? tenantId = null,
        JobType type = JobType.ProcessInboundMessage,
        string payload = """{"k":"v"}""")
    {
        var tenant = tenantId ?? TenantId;
        var id = await CreateQueue().EnqueueAsync(
            NewJob.Create(tenant, type, payload, DateTimeOffset.UtcNow + (availableIn ?? TimeSpan.FromMinutes(-1))),
            CancellationToken.None);
        _created.Add((tenant, id));
        return id;
    }

    private async Task<JobRow> ReadAsync(Guid tenantId, Guid id)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            SELECT status, attempts, max_attempts, product_code, job_type, payload::text, available_at, locked_at, last_error
            FROM jobs WHERE tenant_id = @t AND id = @id
            """);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new JobRow(
            reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetString(3), reader.GetString(4),
            reader.GetString(5), reader.GetFieldValue<DateTimeOffset>(6),
            reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
            reader.IsDBNull(8) ? null : reader.GetString(8));
    }

    private async Task UpdateOwnJobAsync(Guid id, string setClause, Guid? tenantId = null)
    {
        var tenant = tenantId ?? TenantId;
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenant, CancellationToken.None);
        await using var command = scope.CreateCommand($"UPDATE jobs SET {setClause} WHERE tenant_id = @t AND id = @id");
        command.Parameters.AddWithValue("t", tenant);
        command.Parameters.AddWithValue("id", id);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
        await scope.CommitAsync(CancellationToken.None);
    }

    private sealed record JobRow(
        string Status, int Attempts, int MaxAttempts, string ProductCode, string JobType, string Payload,
        DateTimeOffset AvailableAt, DateTimeOffset? LockedAt, string? LastError);

    // ---------- Encolar ----------

    [Fact]
    public async Task EnqueueAsync_ValidJob_PersistsPendingJobWithDatabaseDefaults()
    {
        var availableAt = new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);

        var id = await CreateQueue().EnqueueAsync(
            NewJob.Create(TenantId, JobType.SendOutboundMessage, """{"k":"v"}""", availableAt),
            CancellationToken.None);
        _created.Add((TenantId, id));

        Assert.NotEqual(Guid.Empty, id);
        var row = await ReadAsync(TenantId, id);
        Assert.Equal("pending", row.Status);
        Assert.Equal(0, row.Attempts);
        Assert.Equal(5, row.MaxAttempts);
        Assert.Equal("bot_ia", row.ProductCode);
        Assert.Equal("send_outbound_message", row.JobType);
        Assert.Equal("""{"k": "v"}""", row.Payload);
        Assert.Equal(availableAt, row.AvailableAt);
        Assert.Null(row.LockedAt);
    }

    [Fact]
    public async Task EnqueueAsync_CancelledToken_ThrowsCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateQueue().EnqueueAsync(
            NewJob.Create(TenantId, JobType.ProcessInboundMessage, "{}", DateTimeOffset.UtcNow), cancellation.Token));
    }

    // ---------- Reclamar ----------

    [Fact]
    public async Task ClaimNextAsync_PendingJob_ReturnsItAsProcessingWithAttemptAndLock()
    {
        var id = await EnqueueAsync(type: JobType.ProcessWebhookEvent);

        var claimed = await CreateQueue().ClaimNextAsync(CancellationToken.None);

        Assert.NotNull(claimed);
        Assert.Equal(id, claimed.Id);
        Assert.Equal(TenantId, claimed.TenantId);
        Assert.Equal(JobType.ProcessWebhookEvent, claimed.Type);
        Assert.Equal(1, claimed.Attempt);
        Assert.Equal(5, claimed.MaxAttempts);

        // La reclamación ya está confirmada y coincide con lo guardado.
        var row = await ReadAsync(TenantId, id);
        Assert.Equal("processing", row.Status);
        Assert.Equal(1, row.Attempts);
        Assert.Equal(claimed.LockedAt, row.LockedAt);
    }

    [Fact]
    public async Task ClaimNextAsync_NoEligibleJobs_ReturnsNull()
    {
        Assert.Null(await CreateQueue().ClaimNextAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ClaimNextAsync_FutureJob_IsNotClaimedAndStaysPending()
    {
        var id = await EnqueueAsync(availableIn: TimeSpan.FromHours(1));

        Assert.Null(await CreateQueue().ClaimNextAsync(CancellationToken.None));

        Assert.Equal("pending", (await ReadAsync(TenantId, id)).Status);
    }

    [Fact]
    public async Task ClaimNextAsync_ExhaustedJob_IsNotClaimed()
    {
        var id = await EnqueueAsync();
        await UpdateOwnJobAsync(id, "attempts = max_attempts");

        Assert.Null(await CreateQueue().ClaimNextAsync(CancellationToken.None));

        Assert.Equal("pending", (await ReadAsync(TenantId, id)).Status);
    }

    [Fact]
    public async Task ClaimNextAsync_CancelledToken_ThrowsCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateQueue().ClaimNextAsync(cancellation.Token));
    }

    [Fact]
    public async Task ClaimNextAsync_ConcurrentClaims_NeverAcquireTheSameJob()
    {
        var first = await EnqueueAsync();
        var second = await EnqueueAsync(tenantId: OtherTenantId);
        var queue = CreateQueue();

        var results = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => queue.ClaimNextAsync(CancellationToken.None))));

        var claimedIds = results.Where(result => result is not null).Select(result => result!.Id).ToList();
        Assert.Equal(2, claimedIds.Count);
        Assert.Equal(new[] { first, second }.Order(), claimedIds.Order());
    }

    // ---------- Completar ----------

    [Fact]
    public async Task CompleteAsync_ValidClaim_CompletesJobAndClearsLock()
    {
        var id = await EnqueueAsync();
        var queue = CreateQueue();
        var claimed = await queue.ClaimNextAsync(CancellationToken.None);

        Assert.True(await queue.CompleteAsync(claimed!, CancellationToken.None));

        var row = await ReadAsync(TenantId, id);
        Assert.Equal("completed", row.Status);
        Assert.Null(row.LockedAt);
    }

    [Fact]
    public async Task CompleteAsync_RepeatedCompletion_ReturnsFalse()
    {
        await EnqueueAsync();
        var queue = CreateQueue();
        var claimed = await queue.ClaimNextAsync(CancellationToken.None);
        Assert.True(await queue.CompleteAsync(claimed!, CancellationToken.None));

        Assert.False(await queue.CompleteAsync(claimed!, CancellationToken.None));
    }

    [Fact]
    public async Task CompleteAsync_OtherTenant_IsRejectedAndJobStaysProcessing()
    {
        var id = await EnqueueAsync();
        var queue = CreateQueue();
        var claimed = await queue.ClaimNextAsync(CancellationToken.None);

        Assert.False(await queue.CompleteAsync(claimed! with { TenantId = OtherTenantId }, CancellationToken.None));

        Assert.Equal("processing", (await ReadAsync(TenantId, id)).Status);
    }

    [Fact]
    public async Task CompleteAsync_StaleClaimOfReclaimedJob_IsRejected()
    {
        var id = await EnqueueAsync();
        var queue = CreateQueue();
        var stale = await queue.ClaimNextAsync(CancellationToken.None);

        // Simula la liberación de un job trabado (solo sobre el job de esta prueba) y su nueva reclamación.
        await UpdateOwnJobAsync(id, "status = 'pending', locked_at = NULL");
        var current = await queue.ClaimNextAsync(CancellationToken.None);
        Assert.Equal(id, current!.Id);
        Assert.Equal(2, current.Attempt);

        Assert.False(await queue.CompleteAsync(stale!, CancellationToken.None));
        Assert.Equal("processing", (await ReadAsync(TenantId, id)).Status);

        Assert.True(await queue.CompleteAsync(current, CancellationToken.None));
        Assert.Equal("completed", (await ReadAsync(TenantId, id)).Status);
    }
}
