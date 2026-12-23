using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Jobs;

namespace Akryonix.BotIa.Core.Tests.Jobs;

public class JobProcessorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ProcessNextAsync_EmptyQueue_ReturnsIdle()
    {
        var queue = new FakeJobQueue();
        var processor = CreateProcessor(queue);

        var outcome = await processor.ProcessNextAsync();

        Assert.Equal(JobProcessingOutcome.Idle, outcome);
    }

    [Fact]
    public async Task ProcessNextAsync_ClaimedJob_InvokesMatchingHandler()
    {
        var job = CreateJob(JobType.ProcessInboundMessage);
        var queue = new FakeJobQueue(job);
        var expected = new FakeJobHandler(JobType.ProcessInboundMessage, JobExecutionResult.Completed());
        var processor = CreateProcessor(queue, expected);

        await processor.ProcessNextAsync();

        Assert.Same(job, expected.ReceivedJob);
    }

    [Fact]
    public async Task ProcessNextAsync_CompletedExecution_CompletesJob()
    {
        var job = CreateJob(JobType.SendOutboundMessage);
        var queue = new FakeJobQueue(job);
        var processor = CreateProcessor(queue);

        var outcome = await processor.ProcessNextAsync();

        Assert.Equal(JobProcessingOutcome.Completed, outcome);
        Assert.Same(job, Assert.Single(queue.CompletedJobs));
        Assert.Empty(queue.FailedJobs);
    }

    [Fact]
    public async Task ProcessNextAsync_RetryRequested_ForwardsExplicitTimestamp()
    {
        var retryAt = T0.AddMinutes(17);
        var job = CreateJob(JobType.ProcessWebhookEvent);
        var queue = new FakeJobQueue(job);
        var handler = new FakeJobHandler(job.Type, JobExecutionResult.Retry(retryAt));
        var processor = CreateProcessor(queue, handler);

        var outcome = await processor.ProcessNextAsync();

        Assert.Equal(JobProcessingOutcome.RetryScheduled, outcome);
        var failure = Assert.Single(queue.FailedJobs);
        Assert.Same(job, failure.Job);
        Assert.Equal(retryAt, failure.RetryAt);
    }

    [Fact]
    public async Task ProcessNextAsync_RetryRequestedWithExhaustedAttempts_ReturnsTerminalFailure()
    {
        var retryAt = T0.AddMinutes(17);
        var job = CreateJob(JobType.ProcessWebhookEvent, attempt: 3, maxAttempts: 3);
        var queue = new FakeJobQueue(job);
        var handler = new FakeJobHandler(job.Type, JobExecutionResult.Retry(retryAt));
        var processor = CreateProcessor(queue, handler);

        var outcome = await processor.ProcessNextAsync();

        Assert.Equal(JobProcessingOutcome.TerminalFailure, outcome);
        Assert.Equal(retryAt, Assert.Single(queue.FailedJobs).RetryAt);
    }

    [Fact]
    public async Task ProcessNextAsync_RetryRequestedWithExhaustedAttemptsAndLostClaim_ReturnsLostClaim()
    {
        var job = CreateJob(JobType.ProcessWebhookEvent, attempt: 3, maxAttempts: 3);
        var queue = new FakeJobQueue(job) { TransitionResult = false };
        var handler = new FakeJobHandler(job.Type, JobExecutionResult.Retry(T0.AddMinutes(17)));
        var processor = CreateProcessor(queue, handler);

        var outcome = await processor.ProcessNextAsync();

        Assert.Equal(JobProcessingOutcome.LostClaim, outcome);
    }

    [Fact]
    public async Task ProcessNextAsync_TerminalFailure_FailsWithoutRetryTimestamp()
    {
        var job = CreateJob(JobType.ProcessKnowledgeDocument);
        var queue = new FakeJobQueue(job);
        var handler = new FakeJobHandler(job.Type, JobExecutionResult.TerminalFailure());
        var processor = CreateProcessor(queue, handler);

        var outcome = await processor.ProcessNextAsync();

        Assert.Equal(JobProcessingOutcome.TerminalFailure, outcome);
        Assert.Null(Assert.Single(queue.FailedJobs).RetryAt);
    }

    [Fact]
    public async Task ProcessNextAsync_PersistenceRejectsTransition_ReportsLostClaim()
    {
        var queue = new FakeJobQueue(CreateJob(JobType.SendOutboundMessage)) { TransitionResult = false };
        var processor = CreateProcessor(queue);

        var outcome = await processor.ProcessNextAsync();

        Assert.Equal(JobProcessingOutcome.LostClaim, outcome);
    }

    [Fact]
    public async Task ProcessNextAsync_HandlerThrows_LeavesClaimUnresolved()
    {
        var job = CreateJob(JobType.ProcessInboundMessage);
        var queue = new FakeJobQueue(job);
        var handler = new FakeJobHandler(job.Type, new InvalidOperationException("contenido sensible"));
        var processor = CreateProcessor(queue, handler);

        var outcome = await processor.ProcessNextAsync();

        Assert.Equal(JobProcessingOutcome.Unresolved, outcome);
        Assert.Empty(queue.CompletedJobs);
        Assert.Empty(queue.FailedJobs);
    }

    [Fact]
    public void Constructor_MissingHandler_RejectsBeforeClaiming()
    {
        var queue = new FakeJobQueue();
        var handlers = CreateHandlers().Where(handler => handler.SupportedType != JobType.ProcessWebhookEvent);

        Assert.Throws<ArgumentException>(() => new JobProcessor(queue, handlers));
        Assert.Equal(0, queue.ClaimCount);
    }

    [Fact]
    public void Constructor_DuplicateHandler_RejectsRegistration()
    {
        var queue = new FakeJobQueue();
        var handlers = CreateHandlers().Append(
            new FakeJobHandler(JobType.ProcessWebhookEvent, JobExecutionResult.Completed()));

        Assert.Throws<ArgumentException>(() => new JobProcessor(queue, handlers));
    }

    [Fact]
    public async Task ProcessNextAsync_CallerCancellation_Propagates()
    {
        using var cancellation = new CancellationTokenSource();
        var job = CreateJob(JobType.ProcessInboundMessage);
        var queue = new FakeJobQueue(job);
        var handler = new FakeJobHandler(job.Type, cancellation);
        var processor = CreateProcessor(queue, handler);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => processor.ProcessNextAsync(cancellation.Token));

        Assert.Empty(queue.CompletedJobs);
        Assert.Empty(queue.FailedJobs);
    }

    [Fact]
    public async Task ProcessNextAsync_QueueThrows_PropagatesFailure()
    {
        var failure = new InvalidOperationException("base no disponible");
        var queue = new FakeJobQueue { ClaimException = failure };
        var processor = CreateProcessor(queue);

        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() => processor.ProcessNextAsync());

        Assert.Same(failure, actual);
    }

    [Fact]
    public async Task ProcessNextAsync_CompletionThrows_PropagatesFailure()
    {
        var failure = new InvalidOperationException("base no disponible");
        var queue = new FakeJobQueue(CreateJob(JobType.SendOutboundMessage)) { TransitionException = failure };
        var processor = CreateProcessor(queue);

        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() => processor.ProcessNextAsync());

        Assert.Same(failure, actual);
    }

    private static JobProcessor CreateProcessor(FakeJobQueue queue, FakeJobHandler? replacement = null)
    {
        var handlers = CreateHandlers();
        if (replacement is not null)
        {
            handlers = handlers
                .Where(handler => handler.SupportedType != replacement.SupportedType)
                .Append(replacement)
                .ToArray();
        }

        return new JobProcessor(queue, handlers);
    }

    private static FakeJobHandler[] CreateHandlers() =>
        Enum.GetValues<JobType>()
            .Select(type => new FakeJobHandler(type, JobExecutionResult.Completed()))
            .ToArray();

    private static ClaimedJob CreateJob(JobType type, int attempt = 1, int maxAttempts = 3) =>
        ClaimedJob.Create(Guid.NewGuid(), Guid.NewGuid(), type, "{}", attempt, maxAttempts, T0);

    private sealed class FakeJobHandler : IJobHandler
    {
        private readonly JobExecutionResult? result;
        private readonly Exception? exception;
        private readonly CancellationTokenSource? cancellation;

        public FakeJobHandler(JobType supportedType, JobExecutionResult result)
        {
            SupportedType = supportedType;
            this.result = result;
        }

        public FakeJobHandler(JobType supportedType, Exception exception)
        {
            SupportedType = supportedType;
            this.exception = exception;
        }

        public FakeJobHandler(JobType supportedType, CancellationTokenSource cancellation)
        {
            SupportedType = supportedType;
            this.cancellation = cancellation;
        }

        public JobType SupportedType { get; }

        public ClaimedJob? ReceivedJob { get; private set; }

        public Task<JobExecutionResult> ExecuteAsync(ClaimedJob job, CancellationToken cancellationToken)
        {
            ReceivedJob = job;
            if (cancellation is not null)
            {
                cancellation.Cancel();
                return Task.FromCanceled<JobExecutionResult>(cancellationToken);
            }

            return exception is not null
                ? Task.FromException<JobExecutionResult>(exception)
                : Task.FromResult(result!);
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

        public bool TransitionResult { get; init; } = true;

        public Exception? ClaimException { get; init; }

        public Exception? TransitionException { get; init; }

        public List<ClaimedJob> CompletedJobs { get; } = [];

        public List<(ClaimedJob Job, DateTimeOffset? RetryAt)> FailedJobs { get; } = [];

        public Task<Guid> EnqueueAsync(NewJob job, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ClaimedJob?> ClaimNextAsync(CancellationToken cancellationToken)
        {
            ClaimCount++;
            return ClaimException is not null
                ? Task.FromException<ClaimedJob?>(ClaimException)
                : Task.FromResult(jobs.TryDequeue(out var job) ? job : null);
        }

        public Task<bool> CompleteAsync(ClaimedJob job, CancellationToken cancellationToken)
        {
            if (TransitionException is not null)
            {
                return Task.FromException<bool>(TransitionException);
            }

            CompletedJobs.Add(job);
            return Task.FromResult(TransitionResult);
        }

        public Task<bool> FailAsync(
            ClaimedJob job,
            DateTimeOffset? retryAt,
            CancellationToken cancellationToken)
        {
            if (TransitionException is not null)
            {
                return Task.FromException<bool>(TransitionException);
            }

            FailedJobs.Add((job, retryAt));
            return Task.FromResult(TransitionResult);
        }

        public Task<int> RecoverStaleJobsAsync(
            Guid tenantId,
            DateTimeOffset staleBefore,
            DateTimeOffset retryAt,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
