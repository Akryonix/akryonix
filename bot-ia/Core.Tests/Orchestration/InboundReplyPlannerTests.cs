using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Core.Conversations;
using ConversationModel = Akryonix.BotIa.Core.Conversations.Conversation;
using Akryonix.BotIa.Core.Orchestration;

namespace Akryonix.BotIa.Core.Tests.Orchestration;

public class InboundReplyPlannerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ChannelId = Guid.NewGuid();

    // Lunes 7 de diciembre de 2026, 15:00 UTC = 10:00 en Quito.
    private static readonly DateTimeOffset MondayInHours = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SundayOutOfHours = new(2026, 12, 13, 15, 0, 0, TimeSpan.Zero);

    private static BotConfig Bot(BusinessHours? hours = null) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = TenantId,
        ChannelId = ChannelId,
        SystemPrompt = "Eres el asistente.",
        BusinessHours = hours ?? BusinessHours.AlwaysOpen,
    };

    private static ConversationModel Open(DateTimeOffset lastInbound) =>
        ConversationModel.StartFromInbound(
            Guid.NewGuid(), TenantId, ChannelId, Guid.NewGuid(), null, false, lastInbound);

    private static BusinessHours WeekdaysInQuito(BusinessHoursMode mode)
    {
        var range = new[] { TimeRange.Parse("08:00", "18:00") };
        var days = new Dictionary<DayOfWeek, IReadOnlyList<TimeRange>> { [DayOfWeek.Monday] = range };
        return BusinessHours.Create("America/Guayaquil", mode, days, "Atendemos de lunes a viernes.");
    }

    [Fact]
    public void Decide_NoActiveBot_ReturnsNoActiveBot()
    {
        var decision = InboundReplyPlanner.Decide(null, Open(MondayInHours), MondayInHours);

        Assert.Equal(InboundReplyAction.NoActiveBot, decision.Action);
    }

    [Fact]
    public void Decide_HumanAttending_ReturnsNoReply()
    {
        var human = Open(MondayInHours).HandOffToHuman(null);

        var decision = InboundReplyPlanner.Decide(Bot(), human, MondayInHours);

        Assert.Equal(InboundReplyAction.NoReply, decision.Action);
    }

    [Fact]
    public void Decide_ClosedConversation_ReturnsNoReply()
    {
        var closed = Open(MondayInHours).Close();

        Assert.Equal(InboundReplyAction.NoReply, InboundReplyPlanner.Decide(Bot(), closed, MondayInHours).Action);
    }

    [Fact]
    public void Decide_InHours_GeneratesReplyAndAllowsHandoff()
    {
        var decision = InboundReplyPlanner.Decide(
            Bot(WeekdaysInQuito(BusinessHoursMode.HandoffOnly)), Open(MondayInHours), MondayInHours);

        Assert.Equal(InboundReplyAction.GenerateReply, decision.Action);
        Assert.True(decision.HandoffAllowed);
    }

    [Fact]
    public void Decide_OutOfHoursHandoffOnly_GeneratesReplyWithoutHandoff()
    {
        var decision = InboundReplyPlanner.Decide(
            Bot(WeekdaysInQuito(BusinessHoursMode.HandoffOnly)), Open(SundayOutOfHours), SundayOutOfHours);

        Assert.Equal(InboundReplyAction.GenerateReply, decision.Action);
        Assert.False(decision.HandoffAllowed);
    }

    [Fact]
    public void Decide_OutOfHoursFullMode_ReturnsOutOfHoursMessage()
    {
        var decision = InboundReplyPlanner.Decide(
            Bot(WeekdaysInQuito(BusinessHoursMode.Full)), Open(SundayOutOfHours), SundayOutOfHours);

        Assert.Equal(InboundReplyAction.SendOutOfHoursMessage, decision.Action);
        Assert.Equal("Atendemos de lunes a viernes.", decision.OutOfHoursMessage);
    }

    [Fact]
    public void Decide_LastInboundMoreThan24HoursAgo_StillGeneratesReply_BecauseTelegramHasNoWindow()
    {
        var staleConversation = Open(MondayInHours.AddDays(-5));

        var decision = InboundReplyPlanner.Decide(Bot(), staleConversation, MondayInHours);

        Assert.False(staleConversation.GetCustomerServiceWindow(MondayInHours).IsOpen);
        Assert.Equal(InboundReplyAction.GenerateReply, decision.Action);
    }

    [Fact]
    public void Decide_NullConversation_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => InboundReplyPlanner.Decide(Bot(), null!, MondayInHours));
    }
}
