using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Infrastructure.Jobs;
using Akryonix.BotIa.Infrastructure.Persistence;
using Akryonix.BotIa.Infrastructure.Tests.Database;
using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Tests.Jobs;

/// <summary>
/// Pruebas de integración de la reclamación y recuperación restringidas por tipo y tenant piloto.
/// Cada prueba usa tenants propios, así que no depende de la cola global ni toca jobs ajenos.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class PostgresJobQueueRestrictedClaimTests(DatabaseFixture database) : IAsyncLifetime
{
    private static readonly JobType[] TelegramTypes =
        [JobType.ProcessWebhookEvent, JobType.ProcessInboundMessage, JobType.SendOutboundMessage];

    private readonly List<IsolatedTenant> tenants = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var tenant in tenants)
        {
            await tenant.DeleteAsync(database.DataSource);
        }
    }

    private async Task<IsolatedTenant> NewTenantAsync()
    {
        var tenant = await IsolatedTenant.CreateAsync(database.DataSource);
        tenants.Add(tenant);
        return tenant;
    }

    private PostgresJobQueue Queue => new(database.DataSource);

    private async Task<Guid> InsertJobAsync(
        IsolatedTenant tenant,
        string jobType,
        string status = "pending",
        int attempts = 0,
        int maxAttempts = 5,
        string availableAt = "now() - interval '1 minute'",
        string lockedAt = "NULL")
    {
        var id = Guid.NewGuid();
        await using var scope = await tenant.BeginAsync(database.DataSource);
        await using var command = scope.CreateCommand($$"""
            INSERT INTO jobs (id, tenant_id, product_code, job_type, payload, status, attempts, max_attempts, available_at, locked_at)
            VALUES (@id, @t, 'bot_ia', @type, '{}'::jsonb, @status, @attempts, @max, {{availableAt}}, {{lockedAt}})
            """);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("t", tenant.Id);
        command.Parameters.AddWithValue("type", jobType);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("attempts", attempts);
        command.Parameters.AddWithValue("max", maxAttempts);
        await command.ExecuteNonQueryAsync();
        await scope.CommitAsync(CancellationToken.None);
        return id;
    }

    private async Task<(string Status, int Attempts)> ReadAsync(IsolatedTenant tenant, Guid id)
    {
        await using var scope = await tenant.BeginAsync(database.DataSource);
        await using var command = scope.CreateCommand("SELECT status, attempts FROM jobs WHERE tenant_id = @t AND id = @id");
        command.Parameters.AddWithValue("t", tenant.Id);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetString(0), reader.GetInt32(1));
    }

    [Fact]
    public async Task ClaimNextAsync_Filter_ClaimsSupportedTypeAndLeavesUnsupportedUntouched()
    {
        var pilot = await NewTenantAsync();
        var unsupported = await InsertJobAsync(pilot, "process_knowledge_document");
        var supported = await InsertJobAsync(pilot, "send_outbound_message");
        var filter = JobClaimFilter.Create(TelegramTypes, [pilot.Id]);

        var claimed = await Queue.ClaimNextAsync(filter, CancellationToken.None);

        Assert.NotNull(claimed);
        Assert.Equal(supported, claimed.Id);
        Assert.Equal(JobType.SendOutboundMessage, claimed.Type);
        Assert.Equal(1, claimed.Attempt);
        Assert.Equal(("processing", 1), await ReadAsync(pilot, supported));
        Assert.Null(await Queue.ClaimNextAsync(filter, CancellationToken.None));
        Assert.Equal(("pending", 0), await ReadAsync(pilot, unsupported));
    }

    [Fact]
    public async Task ClaimNextAsync_Filter_NeverClaimsNonConfiguredTenant()
    {
        var pilot = await NewTenantAsync();
        var other = await NewTenantAsync();
        var foreign = await InsertJobAsync(other, "process_inbound_message");
        var filter = JobClaimFilter.Create(TelegramTypes, [pilot.Id]);

        var claimed = await Queue.ClaimNextAsync(filter, CancellationToken.None);

        Assert.Null(claimed);
        Assert.Equal(("pending", 0), await ReadAsync(other, foreign));
    }

    [Fact]
    public async Task ClaimNextAsync_Filter_ClaimsEachConfiguredTenant()
    {
        var first = await NewTenantAsync();
        var second = await NewTenantAsync();
        var firstJob = await InsertJobAsync(first, "process_webhook_event");
        var secondJob = await InsertJobAsync(second, "process_webhook_event");
        var filter = JobClaimFilter.Create(TelegramTypes, [first.Id, second.Id]);

        var one = await Queue.ClaimNextAsync(filter, CancellationToken.None);
        var two = await Queue.ClaimNextAsync(filter, CancellationToken.None);

        Assert.Equal(new[] { firstJob, secondJob }.Order(), new[] { one!.Id, two!.Id }.Order());
    }

    [Fact]
    public async Task ClaimNextAsync_Filter_SkipsFutureAndExhaustedJobs()
    {
        var pilot = await NewTenantAsync();
        var future = await InsertJobAsync(pilot, "send_outbound_message", availableAt: "now() + interval '1 hour'");
        var exhausted = await InsertJobAsync(pilot, "send_outbound_message", attempts: 5, maxAttempts: 5);
        var filter = JobClaimFilter.Create(TelegramTypes, [pilot.Id]);

        Assert.Null(await Queue.ClaimNextAsync(filter, CancellationToken.None));
        Assert.Equal(("pending", 0), await ReadAsync(pilot, future));
        Assert.Equal(("pending", 5), await ReadAsync(pilot, exhausted));
    }

    [Fact]
    public async Task ClaimNextAsync_ConcurrentClaims_NeverClaimSameJobTwice()
    {
        var pilot = await NewTenantAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            ids.Add(await InsertJobAsync(pilot, "process_inbound_message"));
        }

        var filter = JobClaimFilter.Create(TelegramTypes, [pilot.Id]);
        var claims = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Queue.ClaimNextAsync(filter, CancellationToken.None)));

        var claimedIds = claims.Where(claim => claim is not null).Select(claim => claim!.Id).ToList();
        Assert.Equal(6, claimedIds.Count);
        Assert.Equal(claimedIds.Distinct().Count(), claimedIds.Count);
        Assert.Equal(ids.Order(), claimedIds.Order());
    }

    [Theory]
    [InlineData("process_knowledge_document")]
    [InlineData("tipo_inexistente")]
    public async Task Function_InvalidJobType_IsRejected(string jobType)
    {
        var pilot = await NewTenantAsync();

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            CallFunctionAsync("bot_ia", [jobType], [pilot.Id]));

        Assert.Equal("22023", exception.SqlState);
    }

    [Fact]
    public async Task Function_InvalidArguments_AreRejected()
    {
        var pilot = await NewTenantAsync();

        await Assert.ThrowsAsync<PostgresException>(() => CallFunctionAsync("", ["send_outbound_message"], [pilot.Id]));
        await Assert.ThrowsAsync<PostgresException>(() => CallFunctionAsync("bot_ia", [], [pilot.Id]));
        await Assert.ThrowsAsync<PostgresException>(() => CallFunctionAsync("bot_ia", ["send_outbound_message"], []));
        await Assert.ThrowsAsync<PostgresException>(() => CallFunctionAsync("bot_ia", null, [pilot.Id]));
        await Assert.ThrowsAsync<PostgresException>(() => CallFunctionAsync("bot_ia", ["send_outbound_message"], null));
    }

    [Fact]
    public async Task Function_PublicHasNoExecutePrivilegeAndSearchPathIsFixed()
    {
        await using var connection = await database.DataSource.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("""
            SELECT p.prosecdef,
                   has_function_privilege('public', p.oid, 'EXECUTE'),
                   has_function_privilege('akryonix_app', p.oid, 'EXECUTE'),
                   array_to_string(p.proconfig, ',')
            FROM pg_proc p WHERE p.proname = 'claim_next_job_restricted'
            """, connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.True(reader.GetBoolean(0));
        Assert.False(reader.GetBoolean(1));
        Assert.True(reader.GetBoolean(2));
        Assert.Equal("search_path=pg_catalog, public, pg_temp", reader.GetString(3));
    }

    [Fact]
    public async Task RecoverStaleJobsAsync_ByType_RecoversOnlyListedTypesOfTheTenant()
    {
        var pilot = await NewTenantAsync();
        var other = await NewTenantAsync();
        const string stale = "now() - interval '1 hour'";
        var stuck = await InsertJobAsync(pilot, "send_outbound_message", "processing", attempts: 1, lockedAt: stale);
        var exhausted = await InsertJobAsync(pilot, "process_inbound_message", "processing", attempts: 5, lockedAt: stale);
        var unsupported = await InsertJobAsync(pilot, "process_knowledge_document", "processing", attempts: 1, lockedAt: stale);
        var fresh = await InsertJobAsync(pilot, "process_webhook_event", "processing", attempts: 1, lockedAt: "now()");
        var foreign = await InsertJobAsync(other, "send_outbound_message", "processing", attempts: 1, lockedAt: stale);

        var recovered = await Queue.RecoverStaleJobsAsync(
            pilot.Id,
            TelegramTypes,
            DateTimeOffset.UtcNow.AddMinutes(-10),
            DateTimeOffset.UtcNow.AddSeconds(30),
            CancellationToken.None);

        Assert.Equal(2, recovered);
        Assert.Equal(("pending", 1), await ReadAsync(pilot, stuck));
        Assert.Equal(("failed", 5), await ReadAsync(pilot, exhausted));
        Assert.Equal(("processing", 1), await ReadAsync(pilot, unsupported));
        Assert.Equal(("processing", 1), await ReadAsync(pilot, fresh));
        Assert.Equal(("processing", 1), await ReadAsync(other, foreign));
    }

    private async Task CallFunctionAsync(string? product, string[]? types, Guid[]? tenantIds)
    {
        await using var connection = await database.DataSource.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM claim_next_job_restricted(@p, @t, @n)", connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("p", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)product ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("t", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text)
        {
            Value = (object?)types ?? DBNull.Value,
        });
        command.Parameters.Add(new NpgsqlParameter("n", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Uuid)
        {
            Value = (object?)tenantIds ?? DBNull.Value,
        });
        try
        {
            await command.ExecuteScalarAsync();
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }
}
