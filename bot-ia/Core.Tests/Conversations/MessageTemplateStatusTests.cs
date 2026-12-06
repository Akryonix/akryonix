using Akryonix.BotIa.Core.Conversations;

namespace Akryonix.BotIa.Core.Tests.Conversations;

public class MessageTemplateStatusTests
{
    [Fact]
    public void CanBeSent_Approved_IsTrue()
    {
        Assert.True(MessageTemplateStatus.Approved.CanBeSent());
    }

    [Theory]
    [InlineData(MessageTemplateStatus.Draft)]
    [InlineData(MessageTemplateStatus.Pending)]
    [InlineData(MessageTemplateStatus.Rejected)]
    [InlineData(MessageTemplateStatus.Paused)]
    [InlineData(MessageTemplateStatus.Disabled)]
    public void CanBeSent_NotApproved_IsFalse(MessageTemplateStatus status)
    {
        Assert.False(status.CanBeSent());
    }
}
