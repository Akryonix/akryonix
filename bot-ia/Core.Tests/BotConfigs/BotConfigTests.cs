using Akryonix.BotIa.Core.BotConfigs;

namespace Akryonix.BotIa.Core.Tests.BotConfigs;

public class BotConfigTests
{
    [Fact]
    public void Create_ValidConfiguration_ReturnsBot()
    {
        var bot = BotConfig.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            "Ventas",
            "Ayuda al cliente.",
            "friendly",
            "gemini",
            "gemini-2.5-flash",
            EnabledTools.All,
            BusinessHours.AlwaysOpen,
            true);

        Assert.Equal("Ventas", bot.Name);
        Assert.True(bot.IsTenantDefault);
    }

    [Theory]
    [InlineData("", "prompt", "friendly", "gemini", "model")]
    [InlineData("Bot", "", "friendly", "gemini", "model")]
    [InlineData("Bot", "prompt", "", "gemini", "model")]
    [InlineData("Bot", "prompt", "friendly", "", "model")]
    [InlineData("Bot", "prompt", "friendly", "gemini", "")]
    public void Create_RequiredTextIsEmpty_Throws(
        string name,
        string prompt,
        string tone,
        string provider,
        string model)
    {
        Assert.Throws<BotConfigValidationException>(() => BotConfig.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            name,
            prompt,
            tone,
            provider,
            model,
            EnabledTools.All,
            BusinessHours.AlwaysOpen,
            true));
    }
}
