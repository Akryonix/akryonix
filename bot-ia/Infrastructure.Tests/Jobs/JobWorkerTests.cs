using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Infrastructure.Jobs;

namespace Akryonix.BotIa.Infrastructure.Tests.Jobs;

public class JobWorkerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RunAsync_EmptyQueue_WaitsPollingDelay()
    {
        using var cancellation = new CancellationTokenSource();
        var queue = new FakeJobQueue();
        var delay = TimeSpan.FromSeconds(3);
        var waits = new List<TimeSpan>();
        var worker = CreateWorker(queue, delay, (actual, _) =>
        {
            waits.Add(actual);
            cancellation.Cancel();
            return Task.CompletedTask;
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.RunAsync(cancellation.Token));

        Assert.Equal(1, queue.ClaimCount);
        Assert.Equal(delay, Assert.Single(waits));
    }

    [Fact]
    public async Task RunAsync_SuccessiveJobs_ProcessesOneAtATimeUntilIdle()
    {
        using var cancellation = new CancellationTokenSource();
        var queue = new FakeJobQueue(CreateJob(), CreateJob());
        var activeHandlers = 0;
        var maxActiveHandlers = 0;
        var handlers = Enum.GetValues<JobType>().Select(type => new FakeJobHandler(type, async () =>
        {
            activeHandlers++;
            maxActiveHandlers = Math.Max(maxActiveHandlers, activeHandlers);
            await Task.Yield();
            activeHandlers--;
        }));
        var processor = new JobProcessor(queue, handlers);
        var worker = new JobWorker(processor, TimeSpan.FromSeconds(1), (_, _) =>
        {
            cancellation.Cancel();
            return Task.CompletedTask;
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.RunAsync(cancellation.Token));

        Assert.Equal(2, queue.CompletedCount);
        Assert.Equal(1, maxActiveHandlers);
        Assert.Equal(3, queue.ClaimCount);
    }

    [Fact]
    public async Task RunAsync_CancellationRequested_StopsBeforeClaiming()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var queue = new FakeJobQueue(CreateJob());
        var worker = CreateWorker(queue, TimeSpan.FromSeconds(1), (_, _) => Task.CompletedTask);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.RunAsync(cancellation.Token));

        Assert.Equal(0, queue.ClaimCount);
        Assert.Equal(0, queue.CompletedCount);
    }

    private static JobWorker CreateWorker(
        FakeJobQueue queue,
        TimeSpan delay,
        Func<TimeSpan, CancellationToken, Task> delayAsync)
    {
        var handlers = Enum.GetValues<JobType>().Select(type => new FakeJobHandler(type, () => Task.CompletedTask));
        return new JobWorker(new JobProcessor(queue, handlers), delay, delayAsync);
    }

    private static ClaimedJob CreateJob() =>
        ClaimedJob.Create(
            Guid.NewGuid(), Guid.NewGuid(), JobType.SendOutboundMessage, "{}", 1, 3, T0);

    private sealed class FakeJobHandler(JobType supportedType, Func<Task> execute) : IJobHandler
    {
        public JobType SupportedType { get; } = supportedType;

        public async Task<JobExecutionResult> ExecuteAsync(
            ClaimedJob job,
            CancellationToken cancellationToken)
        {
            await execute();
            return JobExecutionResult.Completed();
        }
    }

    private sealed class FakeJobQueue(params ClaimedJob[] jobs) : IJobQueue
    {
        public Task<ClaimedJob?> ClaimNextAsync(JobClaimFilter filter, CancellationToken cancellationToken) =>
            ClaimNextAsync(cancellationToken);

        public Task<int> RecoverStaleJobsAsync(
            Guid tenantId,
            IReadOnlyCollection<JobType> types,
            DateTimeOffset staleBefore,
            DateTimeOffset retryAt,
            CancellationToken cancellationToken) =>
            RecoverStaleJobsAsync(tenantId, staleBefore, retryAt, cancellationToken);

        private readonly Queue<ClaimedJob> jobs = new(jobs);

        public int ClaimCount { get; private set; }

        public int CompletedCount { get; private set; }

        public Task<Guid> EnqueueAsync(NewJob job, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ClaimedJob?> ClaimNextAsync(CancellationToken cancellationToken)
        {
            ClaimCount++;
            return Task.FromResult(jobs.TryDequeue(out var job) ? job : null);
        }

        public Task<bool> CompleteAsync(ClaimedJob job, CancellationToken cancellationToken)
        {
            CompletedCount++;
            return Task.FromResult(true);
        }

        public Task<bool> FailAsync(
            ClaimedJob job,
            DateTimeOffset? retryAt,
            CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<int> RecoverStaleJobsAsync(
            Guid tenantId,
            DateTimeOffset staleBefore,
            DateTimeOffset retryAt,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
