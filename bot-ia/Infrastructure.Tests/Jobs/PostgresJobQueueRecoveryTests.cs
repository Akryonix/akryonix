using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Infrastructure.Jobs;

namespace Akryonix.BotIa.Infrastructure.Tests.Jobs;

// Pruebas de transiciones de fallo y recuperación de jobs trabados.
// Comparten ayudantes y aislamiento de cola con PostgresJobQueueTests.
public partial class PostgresJobQueueTests
{
    private static readonly DateTimeOffset RetryAt = new(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private async Task<ClaimedJob> EnqueueAndClaimAsync(Guid? tenantId = null)
    {
        await EnqueueAsync(tenantId: tenantId);
        return (await CreateQueue().ClaimNextAsync(CancellationToken.None))!;
    }

    // ---------- FailAsync ----------

    [Fact]
    public async Task FailAsync_RetryAtWithAttemptsRemaining_ReturnsToPendingWithoutIncrementingAttempts()
    {
        var claimed = await EnqueueAndClaimAsync();

        Assert.True(await CreateQueue().FailAsync(claimed, RetryAt, CancellationToken.None));

        var row = await ReadAsync(TenantId, claimed.Id);
        Assert.Equal("pending", row.Status);
        Assert.Equal(RetryAt, row.AvailableAt);
        Assert.Equal(1, row.Attempts);
        Assert.Null(row.LockedAt);
        Assert.Equal(PostgresJobQueue.FailureReason, row.LastError);
    }

    [Fact]
    public async Task FailAsync_FutureRetry_IsNotClaimedUntilAvailable()
    {
        var claimed = await EnqueueAndClaimAsync();
        var queue = CreateQueue();
        Assert.True(await queue.FailAsync(claimed, DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None));

        Assert.Null(await queue.ClaimNextAsync(CancellationToken.None));

        // Con una fecha ya vencida el job vuelve a ser elegible y el reclamo suma el intento.
        var second = await EnqueueAndClaimAsync();
        Assert.True(await queue.FailAsync(second, DateTimeOffset.UtcNow.AddMinutes(-1), CancellationToken.None));
        var reclaimed = await queue.ClaimNextAsync(CancellationToken.None);
        Assert.Equal(second.Id, reclaimed!.Id);
        Assert.Equal(2, reclaimed.Attempt);
    }

    [Fact]
    public async Task FailAsync_AttemptsExhausted_MarksFailedEvenWithRetryAt()
    {
        var id = await EnqueueAsync();
        await UpdateOwnJobAsync(id, "attempts = max_attempts - 1");
        var claimed = (await CreateQueue().ClaimNextAsync(CancellationToken.None))!;
        Assert.Equal(claimed.MaxAttempts, claimed.Attempt);
        var availableBefore = (await ReadAsync(TenantId, id)).AvailableAt;

        Assert.True(await CreateQueue().FailAsync(claimed, RetryAt, CancellationToken.None));

        var row = await ReadAsync(TenantId, id);
        Assert.Equal("failed", row.Status);
        Assert.Equal(claimed.MaxAttempts, row.Attempts);
        Assert.Equal(availableBefore, row.AvailableAt);
        Assert.Null(row.LockedAt);
    }

    [Fact]
    public async Task FailAsync_WithoutRetryAt_MarksFailedWithoutIncrementingAttempts()
    {
        var claimed = await EnqueueAndClaimAsync();

        Assert.True(await CreateQueue().FailAsync(claimed, retryAt: null, CancellationToken.None));

        var row = await ReadAsync(TenantId, claimed.Id);
        Assert.Equal("failed", row.Status);
        Assert.Equal(1, row.Attempts);
        Assert.Null(row.LockedAt);
        Assert.Equal(PostgresJobQueue.FailureReason, row.LastError);
    }

    [Fact]
    public async Task FailAsync_StaleClaimOfReclaimedJob_IsRejected()
    {
        var queue = CreateQueue();
        var stale = await EnqueueAndClaimAsync();
        await UpdateOwnJobAsync(stale.Id, "status = 'pending', locked_at = NULL");
        var current = (await queue.ClaimNextAsync(CancellationToken.None))!;
        Assert.Equal(2, current.Attempt);

        Assert.False(await queue.FailAsync(stale, retryAt: null, CancellationToken.None));

        var row = await ReadAsync(TenantId, stale.Id);
        Assert.Equal("processing", row.Status);
        Assert.Equal(current.LockedAt, row.LockedAt);
        Assert.Equal(2, row.Attempts);
    }

    [Fact]
    public async Task FailAsync_RepeatedFailure_DoesNotModifyTheJobAgain()
    {
        var queue = CreateQueue();
        var claimed = await EnqueueAndClaimAsync();
        Assert.True(await queue.FailAsync(claimed, RetryAt, CancellationToken.None));
        var afterFirst = await ReadAsync(TenantId, claimed.Id);

        Assert.False(await queue.FailAsync(claimed, retryAt: null, CancellationToken.None));

        Assert.Equal(afterFirst, await ReadAsync(TenantId, claimed.Id));
    }

    [Fact]
    public async Task FailAsync_OtherTenant_IsRejectedAndJobStaysProcessing()
    {
        var claimed = await EnqueueAndClaimAsync();

        Assert.False(await CreateQueue().FailAsync(
            claimed with { TenantId = OtherTenantId }, retryAt: null, CancellationToken.None));

        Assert.Equal("processing", (await ReadAsync(TenantId, claimed.Id)).Status);
    }

    [Fact]
    public async Task FailAsync_CancelledToken_ThrowsCancellation()
    {
        var claimed = await EnqueueAndClaimAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateQueue().FailAsync(claimed, retryAt: null, cancellation.Token));

        Assert.Equal("processing", (await ReadAsync(TenantId, claimed.Id)).Status);
    }

    // ---------- RecoverStaleJobsAsync ----------

    [Fact]
    public async Task RecoverStaleJobsAsync_StaleProcessingJob_ReturnsToPendingAtRetryAt()
    {
        var claimed = await EnqueueAndClaimAsync();

        var recovered = await CreateQueue().RecoverStaleJobsAsync(
            TenantId, claimed.LockedAt.AddSeconds(1), RetryAt, CancellationToken.None);

        Assert.Equal(1, recovered);
        var row = await ReadAsync(TenantId, claimed.Id);
        Assert.Equal("pending", row.Status);
        Assert.Equal(RetryAt, row.AvailableAt);
        Assert.Equal(1, row.Attempts);
        Assert.Null(row.LockedAt);
        Assert.Equal(PostgresJobQueue.StaleRecoveryReason, row.LastError);
    }

    [Fact]
    public async Task RecoverStaleJobsAsync_ExhaustedStaleJob_BecomesFailed()
    {
        var id = await EnqueueAsync();
        await UpdateOwnJobAsync(id, "attempts = max_attempts - 1");
        var claimed = (await CreateQueue().ClaimNextAsync(CancellationToken.None))!;

        var recovered = await CreateQueue().RecoverStaleJobsAsync(
            TenantId, claimed.LockedAt.AddSeconds(1), RetryAt, CancellationToken.None);

        Assert.Equal(1, recovered);
        var row = await ReadAsync(TenantId, id);
        Assert.Equal("failed", row.Status);
        Assert.Null(row.LockedAt);
        Assert.Equal(PostgresJobQueue.StaleRecoveryReason, row.LastError);
    }

    [Fact]
    public async Task RecoverStaleJobsAsync_NonStaleJob_RemainsUnchanged()
    {
        var claimed = await EnqueueAndClaimAsync();
        var before = await ReadAsync(TenantId, claimed.Id);

        var recovered = await CreateQueue().RecoverStaleJobsAsync(
            TenantId, claimed.LockedAt.AddHours(-1), RetryAt, CancellationToken.None);

        Assert.Equal(0, recovered);
        Assert.Equal(before, await ReadAsync(TenantId, claimed.Id));
    }

    [Fact]
    public async Task RecoverStaleJobsAsync_PendingCompletedAndFailedJobs_RemainUnchanged()
    {
        var queue = CreateQueue();
        var completed = await EnqueueAndClaimAsync();
        Assert.True(await queue.CompleteAsync(completed, CancellationToken.None));
        var failed = await EnqueueAndClaimAsync();
        Assert.True(await queue.FailAsync(failed, retryAt: null, CancellationToken.None));
        var pending = await EnqueueAsync(availableIn: TimeSpan.FromHours(1));
        var before = new[]
        {
            await ReadAsync(TenantId, completed.Id), await ReadAsync(TenantId, failed.Id), await ReadAsync(TenantId, pending),
        };

        var recovered = await queue.RecoverStaleJobsAsync(
            TenantId, DateTimeOffset.UtcNow.AddDays(1), RetryAt, CancellationToken.None);

        Assert.Equal(0, recovered);
        Assert.Equal(
            before,
            new[]
            {
                await ReadAsync(TenantId, completed.Id), await ReadAsync(TenantId, failed.Id), await ReadAsync(TenantId, pending),
            });
    }

    [Fact]
    public async Task RecoverStaleJobsAsync_OtherTenant_DoesNotModifyThatTenantsJobs()
    {
        var other = await EnqueueAndClaimAsync(OtherTenantId);
        var before = await ReadAsync(OtherTenantId, other.Id);

        var recovered = await CreateQueue().RecoverStaleJobsAsync(
            TenantId, DateTimeOffset.UtcNow.AddDays(1), RetryAt, CancellationToken.None);

        Assert.Equal(0, recovered);
        Assert.Equal(before, await ReadAsync(OtherTenantId, other.Id));
    }

    [Fact]
    public async Task RecoverStaleJobsAsync_OnlyRecoversJobsOfTheGivenTenant()
    {
        var own = await EnqueueAndClaimAsync();
        var other = await EnqueueAndClaimAsync(OtherTenantId);

        var recovered = await CreateQueue().RecoverStaleJobsAsync(
            TenantId, DateTimeOffset.UtcNow.AddDays(1), RetryAt, CancellationToken.None);

        Assert.Equal(1, recovered);
        Assert.Equal("pending", (await ReadAsync(TenantId, own.Id)).Status);
        Assert.Equal("processing", (await ReadAsync(OtherTenantId, other.Id)).Status);
    }

    [Fact]
    public async Task RecoverStaleJobsAsync_EmptyTenant_Throws()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => CreateQueue().RecoverStaleJobsAsync(
            Guid.Empty, DateTimeOffset.UtcNow, RetryAt, CancellationToken.None));
    }

    [Fact]
    public async Task RecoverStaleJobsAsync_CancelledToken_ThrowsCancellation()
    {
        var claimed = await EnqueueAndClaimAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateQueue().RecoverStaleJobsAsync(
            TenantId, claimed.LockedAt.AddSeconds(1), RetryAt, cancellation.Token));

        Assert.Equal("processing", (await ReadAsync(TenantId, claimed.Id)).Status);
    }

    [Fact]
    public async Task CompleteAsync_OldClaimOfRecoveredJob_IsRejected()
    {
        var queue = CreateQueue();
        var claimed = await EnqueueAndClaimAsync();
        await queue.RecoverStaleJobsAsync(TenantId, claimed.LockedAt.AddSeconds(1), RetryAt, CancellationToken.None);

        Assert.False(await queue.CompleteAsync(claimed, CancellationToken.None));

        Assert.Equal("pending", (await ReadAsync(TenantId, claimed.Id)).Status);
    }

    [Fact]
    public async Task CompleteAndRecoverStaleJobs_Concurrently_LeaveExactlyOneConsistentOutcome()
    {
        var queue = CreateQueue();

        for (var i = 0; i < 10; i++)
        {
            var claimed = await EnqueueAndClaimAsync();
            var retryAt = DateTimeOffset.UtcNow.AddHours(1);
            var staleBefore = claimed.LockedAt.AddSeconds(1);

            var complete = Task.Run(() => queue.CompleteAsync(claimed, CancellationToken.None));
            var recover = Task.Run(() => queue.RecoverStaleJobsAsync(TenantId, staleBefore, retryAt, CancellationToken.None));
            var completed = await complete;
            var recovered = await recover;

            Assert.True(completed ^ recovered == 1, "Debe ganar exactamente una de las dos operaciones.");
            var row = await ReadAsync(TenantId, claimed.Id);
            Assert.Equal(completed ? "completed" : "pending", row.Status);
            Assert.Null(row.LockedAt);
        }
    }
}
