using Akryonix.BotIa.Core.BotConfigs;

namespace Akryonix.BotIa.Core.Tests.BotConfigs;

public class BotConfigSelectorTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid OtherTenantId = Guid.NewGuid();
    private static readonly Guid ChannelId = Guid.NewGuid();
    private static readonly Guid OtherChannelId = Guid.NewGuid();

    private static BotConfig Bot(Guid tenantId, Guid? channelId, bool isActive = true) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        ChannelId = channelId,
        SystemPrompt = "Prompt de prueba",
        IsActive = isActive,
    };

    [Fact]
    public void Select_PrefersActiveChannelBot()
    {
        var channelBot = Bot(TenantId, ChannelId);
        var defaultBot = Bot(TenantId, channelId: null);

        var selected = BotConfigSelector.Select([defaultBot, channelBot], TenantId, ChannelId);

        Assert.Same(channelBot, selected);
    }

    [Fact]
    public void Select_WithoutChannelBot_UsesTenantDefault()
    {
        var otherChannelBot = Bot(TenantId, OtherChannelId);
        var defaultBot = Bot(TenantId, channelId: null);

        var selected = BotConfigSelector.Select([otherChannelBot, defaultBot], TenantId, ChannelId);

        Assert.Same(defaultBot, selected);
    }

    [Fact]
    public void Select_IgnoresInactiveBots()
    {
        var inactiveChannelBot = Bot(TenantId, ChannelId, isActive: false);
        var defaultBot = Bot(TenantId, channelId: null);

        var selected = BotConfigSelector.Select([inactiveChannelBot, defaultBot], TenantId, ChannelId);

        Assert.Same(defaultBot, selected);
    }

    [Fact]
    public void Select_IgnoresBotsFromOtherTenants()
    {
        var otherTenantBot = Bot(OtherTenantId, ChannelId);

        var selected = BotConfigSelector.Select([otherTenantBot], TenantId, ChannelId);

        Assert.Null(selected);
    }

    [Fact]
    public void Select_NoActiveBot_ReturnsNull()
    {
        var selected = BotConfigSelector.Select([], TenantId, ChannelId);

        Assert.Null(selected);
    }
}
