using Akryonix.BotIa.Core.BotConfigs;

namespace Akryonix.BotIa.Core.Tests.BotConfigs;

public class EnabledToolsTests
{
    [Fact]
    public void All_EnablesEveryTool()
    {
        Assert.Equal(new EnabledTools(Catalog: true, Leads: true, Faq: true, Handoff: true), EnabledTools.All);
    }

    [Fact]
    public void FromFlags_ReadsEachKey()
    {
        var flags = new Dictionary<string, bool>
        {
            ["catalog"] = true,
            ["leads"] = false,
            ["faq"] = true,
            ["handoff"] = false,
        };

        var tools = EnabledTools.FromFlags(flags);

        Assert.Equal(new EnabledTools(Catalog: true, Leads: false, Faq: true, Handoff: false), tools);
    }

    [Fact]
    public void FromFlags_MissingKeys_AreDisabled()
    {
        var flags = new Dictionary<string, bool> { ["faq"] = true };

        var tools = EnabledTools.FromFlags(flags);

        Assert.Equal(new EnabledTools(Catalog: false, Leads: false, Faq: true, Handoff: false), tools);
    }
}
