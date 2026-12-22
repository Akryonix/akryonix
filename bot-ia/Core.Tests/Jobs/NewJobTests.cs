using Akryonix.BotIa.Core.Jobs;

namespace Akryonix.BotIa.Core.Tests.Jobs;

public class NewJobTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Create_ValidData_ReturnsJob()
    {
        var tenantId = Guid.NewGuid();

        var job = NewJob.Create(tenantId, JobType.ProcessInboundMessage, """{"a":1}""", T0);

        Assert.Equal(tenantId, job.TenantId);
        Assert.Equal(JobType.ProcessInboundMessage, job.Type);
        Assert.Equal("""{"a":1}""", job.PayloadJson);
        Assert.Equal(T0, job.AvailableAt);
    }

    [Fact]
    public void Create_EmptyTenant_Throws() =>
        Assert.Throws<JobValidationException>(() => NewJob.Create(Guid.Empty, JobType.SendOutboundMessage, "{}", T0));

    [Fact]
    public void Create_UnknownType_Throws() =>
        Assert.Throws<JobValidationException>(() => NewJob.Create(Guid.NewGuid(), (JobType)99, "{}", T0));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{no es json")]
    [InlineData("[1,2]")]
    [InlineData("\"texto\"")]
    [InlineData("null")]
    public void Create_InvalidPayload_Throws(string payload) =>
        Assert.Throws<JobValidationException>(() =>
            NewJob.Create(Guid.NewGuid(), JobType.ProcessWebhookEvent, payload, T0));

    [Fact]
    public void ToString_DoesNotIncludePayload()
    {
        var job = NewJob.Create(Guid.NewGuid(), JobType.ProcessInboundMessage, """{"secreto":"abc123"}""", T0);

        Assert.DoesNotContain("abc123", job.ToString());
    }
}
