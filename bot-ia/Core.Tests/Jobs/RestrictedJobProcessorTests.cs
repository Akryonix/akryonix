using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Jobs;

namespace Akryonix.BotIa.Core.Tests.Jobs;

public class RestrictedJobProcessorTests
{
    private static readonly Guid TenantA = Guid.Parse("00000000-0000-4000-a000-0000000000a1");
    private static readonly Guid TenantB = Guid.Parse("00000000-0000-4000-a000-0000000000b2");
    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static readonly JobType[] TelegramTypes =
        [JobType.ProcessWebhookEvent, JobType.ProcessInboundMessage, JobType.SendOutboundMessage];

    // ---------- JobClaimFilter ----------

    [Fact]
    public void Create_ValidValues_KeepsTypesAndTenants()
    {
        var filter = JobClaimFilter.Create(TelegramTypes, [TenantA, TenantB]);

        Assert.Equal(TelegramTypes, filter.Types);
        Assert.Equal([TenantA, TenantB], filter.TenantIds);
    }

    [Fact]
    public void Create_EmptyTypes_Throws() =>
        Assert.Throws<ArgumentException>(() => JobClaimFilter.Create([], [TenantA]));

    [Fact]
    public void Create_EmptyTenants_Throws() =>
        Assert.Throws<ArgumentException>(() => JobClaimFilter.Create(TelegramTypes, []));

    [Fact]
    public void Create_EmptyTenantId_Throws() =>
        Assert.Throws<ArgumentException>(() => JobClaimFilter.Create(TelegramTypes, [Guid.Empty]));

    [Fact]
    public void Create_DuplicateTenant_Throws() =>
        Assert.Throws<ArgumentException>(() => JobClaimFilter.Create(TelegramTypes, [TenantA, TenantA]));

    [Fact]
    public void Create_DuplicateOrUnknownType_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
            JobClaimFilter.Create([JobType.SendOutboundMessage, JobType.SendOutboundMessage], [TenantA]));
        Assert.Throws<ArgumentException>(() => JobClaimFilter.Create([(JobType)999], [TenantA]));
    }

    [Fact]
    public void Create_TooManyTenants_Throws()
    {
        var tenants = Enumerable.Range(0, JobClaimFilter.MaxTenants + 1).Select(_ => Guid.NewGuid());

        Assert.Throws<ArgumentException>(() => JobClaimFilter.Create(TelegramTypes, tenants));
    }

    // ---------- JobProcessor restringido ----------

    [Fact]
    public void Constructor_FilterWithoutHandlerForAType_Throws()
    {
        var filter = JobClaimFilter.Create(TelegramTypes, [TenantA]);

        Assert.Throws<ArgumentException>(() => new JobProcessor(
            new RestrictedQueue(),
            [new Handler(JobType.ProcessWebhookEvent), new Handler(JobType.ProcessInboundMessage)],
            filter));
    }

    [Fact]
    public void Constructor_HandlerOutsideFilter_Throws()
    {
        var filter = JobClaimFilter.Create([JobType.SendOutboundMessage], [TenantA]);

        Assert.Throws<ArgumentException>(() => new JobProcessor(
            new RestrictedQueue(),
            [new Handler(JobType.SendOutboundMessage), new Handler(JobType.ProcessKnowledgeDocument)],
            filter));
    }

    [Fact]
    public void Constructor_DuplicateHandler_Throws()
    {
        var filter = JobClaimFilter.Create([JobType.SendOutboundMessage], [TenantA]);

        Assert.Throws<ArgumentException>(() => new JobProcessor(
            new RestrictedQueue(),
            [new Handler(JobType.SendOutboundMessage), new Handler(JobType.SendOutboundMessage)],
            filter));
    }

    [Fact]
    public void Constructor_GeneralOverload_StillRequiresEveryJobType() =>
        Assert.Throws<ArgumentException>(() => new JobProcessor(
            new RestrictedQueue(),
            TelegramTypes.Select(type => (IJobHandler)new Handler(type))));

    [Fact]
    public async Task ProcessNextAsync_RestrictedProcessor_ClaimsOnlyThroughFilter()
    {
        var filter = JobClaimFilter.Create(TelegramTypes, [TenantA]);
        var job = ClaimedJob.Create(Guid.NewGuid(), TenantA, JobType.SendOutboundMessage, "{}", 1, 5, T0);
        var queue = new RestrictedQueue(job);
        var handler = new Handler(JobType.SendOutboundMessage);
        var processor = new JobProcessor(
            queue,
            [new Handler(JobType.ProcessWebhookEvent), new Handler(JobType.ProcessInboundMessage), handler],
            filter);

        var outcome = await processor.ProcessNextAsync();

        Assert.Equal(JobProcessingOutcome.Completed, outcome);
        Assert.Same(filter, queue.UsedFilter);
        Assert.Equal(0, queue.UnfilteredClaims);
        Assert.Same(job, handler.Received);
    }

    [Fact]
    public async Task ProcessNextAsync_QueueReturnsTypeWithoutHandler_LeavesJobUnresolved()
    {
        var filter = JobClaimFilter.Create([JobType.SendOutboundMessage], [TenantA]);
        var rogue = ClaimedJob.Create(Guid.NewGuid(), TenantA, JobType.ProcessKnowledgeDocument, "{}", 1, 5, T0);
        var queue = new RestrictedQueue(rogue);
        var processor = new JobProcessor(queue, [new Handler(JobType.SendOutboundMessage)], filter);

        var outcome = await processor.ProcessNextAsync();

        Assert.Equal(JobProcessingOutcome.Unresolved, outcome);
        Assert.Empty(queue.Completed);
        Assert.Empty(queue.Failed);
    }

    private sealed class Handler(JobType type) : IJobHandler
    {
        public JobType SupportedType => type;

        public ClaimedJob? Received { get; private set; }

        public Task<JobExecutionResult> ExecuteAsync(ClaimedJob job, CancellationToken cancellationToken)
        {
            Received = job;
            return Task.FromResult(JobExecutionResult.Completed());
        }
    }

    private sealed class RestrictedQueue(params ClaimedJob[] jobs) : IJobQueue
    {
        private readonly Queue<ClaimedJob> jobs = new(jobs);

        public JobClaimFilter? UsedFilter { get; private set; }

        public int UnfilteredClaims { get; private set; }

        public List<ClaimedJob> Completed { get; } = [];

        public List<ClaimedJob> Failed { get; } = [];

        public Task<Guid> EnqueueAsync(NewJob job, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ClaimedJob?> ClaimNextAsync(CancellationToken cancellationToken)
        {
            UnfilteredClaims++;
            return Task.FromResult(jobs.TryDequeue(out var job) ? job : null);
        }

        public Task<ClaimedJob?> ClaimNextAsync(JobClaimFilter filter, CancellationToken cancellationToken)
        {
            UsedFilter = filter;
            return Task.FromResult(jobs.TryDequeue(out var job) ? job : null);
        }

        public Task<bool> CompleteAsync(ClaimedJob job, CancellationToken cancellationToken)
        {
            Completed.Add(job);
            return Task.FromResult(true);
        }

        public Task<bool> FailAsync(ClaimedJob job, DateTimeOffset? retryAt, CancellationToken cancellationToken)
        {
            Failed.Add(job);
            return Task.FromResult(true);
        }

        public Task<int> RecoverStaleJobsAsync(
            Guid tenantId, DateTimeOffset staleBefore, DateTimeOffset retryAt, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> RecoverStaleJobsAsync(
            Guid tenantId,
            IReadOnlyCollection<JobType> types,
            DateTimeOffset staleBefore,
            DateTimeOffset retryAt,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
