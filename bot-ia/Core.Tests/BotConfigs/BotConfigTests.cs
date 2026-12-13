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

    [Fact]
    public void Create_FieldsAtMaximumLength_ReturnsBot()
    {
        var bot = BotConfig.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            new string('n', BotConfig.MaxNameLength),
            "prompt",
            new string('t', BotConfig.MaxToneLength),
            "GEMINI",
            new string('m', BotConfig.MaxLlmModelLength),
            EnabledTools.All,
            BusinessHours.AlwaysOpen,
            true);

        Assert.Equal(BotConfig.MaxNameLength, bot.Name.Length);
        Assert.Equal(BotConfig.MaxToneLength, bot.Tone.Length);
        Assert.Equal(BotConfig.DefaultLlmProvider, bot.LlmProvider);
        Assert.Equal(BotConfig.MaxLlmModelLength, bot.LlmModel.Length);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("tone")]
    [InlineData("provider")]
    [InlineData("model")]
    public void Create_FieldExceedsMaximumLength_ThrowsSpanishValidation(string field)
    {
        var name = field == "name" ? new string('n', BotConfig.MaxNameLength + 1) : "Bot";
        var tone = field == "tone" ? new string('t', BotConfig.MaxToneLength + 1) : "friendly";
        var provider = field == "provider"
            ? new string('p', BotConfig.MaxLlmProviderLength + 1)
            : "gemini";
        var model = field == "model" ? new string('m', BotConfig.MaxLlmModelLength + 1) : "model";

        var exception = Assert.Throws<BotConfigValidationException>(() => BotConfig.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            name,
            "prompt",
            tone,
            provider,
            model,
            EnabledTools.All,
            BusinessHours.AlwaysOpen,
            true));

        Assert.Contains("no puede superar", exception.Message);
    }

    [Fact]
    public void Create_ProviderIsNotGemini_ThrowsSpanishValidation()
    {
        var exception = Assert.Throws<BotConfigValidationException>(() => BotConfig.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            "Bot",
            "prompt",
            "friendly",
            "openai",
            "model",
            EnabledTools.All,
            BusinessHours.AlwaysOpen,
            true));

        Assert.Contains("único proveedor", exception.Message);
        Assert.Contains("gemini", exception.Message);
    }
}
