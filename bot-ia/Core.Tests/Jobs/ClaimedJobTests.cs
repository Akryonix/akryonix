using Akryonix.BotIa.Core.Jobs;

namespace Akryonix.BotIa.Core.Tests.Jobs;

public class ClaimedJobTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Create_ValidData_ReturnsClaimedJob()
    {
        var id = Guid.NewGuid();
        var tenantId = Guid.NewGuid();

        var job = ClaimedJob.Create(id, tenantId, JobType.SendOutboundMessage, "{}", 2, 5, T0);

        Assert.Equal(id, job.Id);
        Assert.Equal(tenantId, job.TenantId);
        Assert.Equal(2, job.Attempt);
        Assert.Equal(5, job.MaxAttempts);
        Assert.Equal(T0, job.LockedAt);
    }

    [Fact]
    public void Create_EmptyIdOrTenant_Throws()
    {
        Assert.Throws<JobValidationException>(() =>
            ClaimedJob.Create(Guid.Empty, Guid.NewGuid(), JobType.SendOutboundMessage, "{}", 1, 5, T0));
        Assert.Throws<JobValidationException>(() =>
            ClaimedJob.Create(Guid.NewGuid(), Guid.Empty, JobType.SendOutboundMessage, "{}", 1, 5, T0));
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(-1, 5)]
    [InlineData(6, 5)]
    public void Create_InconsistentAttempts_Throws(int attempt, int maxAttempts) =>
        Assert.Throws<JobValidationException>(() =>
            ClaimedJob.Create(Guid.NewGuid(), Guid.NewGuid(), JobType.SendOutboundMessage, "{}", attempt, maxAttempts, T0));

    [Fact]
    public void Create_InvalidPayload_Throws() =>
        Assert.Throws<JobValidationException>(() =>
            ClaimedJob.Create(Guid.NewGuid(), Guid.NewGuid(), JobType.SendOutboundMessage, "no json", 1, 5, T0));

    [Fact]
    public void ToString_DoesNotIncludePayload()
    {
        var job = ClaimedJob.Create(
            Guid.NewGuid(), Guid.NewGuid(), JobType.SendOutboundMessage, """{"secreto":"abc123"}""", 1, 5, T0);

        Assert.DoesNotContain("abc123", job.ToString());
    }
}
