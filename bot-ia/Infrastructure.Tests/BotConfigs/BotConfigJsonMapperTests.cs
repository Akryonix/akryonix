using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Infrastructure.BotConfigs;

namespace Akryonix.BotIa.Infrastructure.Tests.BotConfigs;

/// <summary>Pruebas de la lectura de los JSON de bot_configs. No necesitan base de datos.</summary>
public class BotConfigJsonMapperTests
{
    private const string QuitoHours = """
        {
          "time_zone": "America/Guayaquil",
          "mode": "full",
          "days": {
            "monday": [{ "open": "08:00", "close": "18:00" }],
            "friday": [{ "open": "08:00", "close": "13:00" }, { "open": "14:00", "close": "18:00" }]
          },
          "out_of_hours_message": "Atendemos de 8:00 a 18:00."
        }
        """;

    // ---------- business_hours ----------

    [Fact]
    public void ParseBusinessHours_EmptyObject_IsAlwaysOpen()
    {
        var hours = BotConfigJsonMapper.ParseBusinessHours("{}");

        Assert.True(hours.IsAlwaysOpen);
    }

    [Fact]
    public void ParseBusinessHours_FullConfiguration_ReadsEveryField()
    {
        var hours = BotConfigJsonMapper.ParseBusinessHours(QuitoHours);

        Assert.False(hours.IsAlwaysOpen);
        Assert.Equal("America/Guayaquil", hours.TimeZoneId);
        Assert.Equal(BusinessHoursMode.Full, hours.Mode);
        Assert.Equal("Atendemos de 8:00 a 18:00.", hours.OutOfHoursMessage);
        Assert.Single(hours.Days[DayOfWeek.Monday]);
        Assert.Equal(2, hours.Days[DayOfWeek.Friday].Count);
        Assert.False(hours.Days.ContainsKey(DayOfWeek.Sunday));
    }

    [Fact]
    public void ParseBusinessHours_WithoutMode_UsesHandoffOnly()
    {
        const string json = """
            { "time_zone": "America/Caracas",
              "days": { "monday": [{ "open": "08:00", "close": "18:00" }] },
              "out_of_hours_message": "Cerrado." }
            """;

        var hours = BotConfigJsonMapper.ParseBusinessHours(json);

        Assert.Equal(BusinessHoursMode.HandoffOnly, hours.Mode);
    }

    [Theory]
    [InlineData("""{ "time_zone": "America/Guayaquil", "mode": "siempre", "days": { "monday": [{ "open": "08:00", "close": "18:00" }] }, "out_of_hours_message": "x" }""")]
    [InlineData("""{ "time_zone": "America/Guayaquil", "days": { "lunes": [{ "open": "08:00", "close": "18:00" }] }, "out_of_hours_message": "x" }""")]
    [InlineData("""{ "time_zone": "America/Guayaquil", "days": { "monday": [{ "open": "08:00", "close": "18:00" }] } }""")]
    [InlineData("""{ "time_zone": "Quito", "days": { "monday": [{ "open": "08:00", "close": "18:00" }] }, "out_of_hours_message": "x" }""")]
    [InlineData("""{ "time_zone": "America/Guayaquil", "days": { "monday": [{ "open": "18:00", "close": "08:00" }] }, "out_of_hours_message": "x" }""")]
    [InlineData("""{ "time_zone": "America/Guayaquil", "out_of_hours_message": "x" }""")]
    [InlineData("""[]""")]
    [InlineData("""no es json""")]
    public void ParseBusinessHours_InvalidConfiguration_Throws(string json)
    {
        Assert.Throws<BotConfigValidationException>(() => BotConfigJsonMapper.ParseBusinessHours(json));
    }

    // ---------- enabled_tools ----------

    [Fact]
    public void ParseEnabledTools_ReadsFlagsAndMissingKeysAreDisabled()
    {
        var tools = BotConfigJsonMapper.ParseEnabledTools("""{ "catalog": true, "faq": false }""");

        Assert.Equal(new EnabledTools(Catalog: true, Leads: false, Faq: false, Handoff: false), tools);
    }

    [Fact]
    public void ParseEnabledTools_NonBooleanValue_Throws()
    {
        Assert.Throws<BotConfigValidationException>(
            () => BotConfigJsonMapper.ParseEnabledTools("""{ "catalog": "si" }"""));
    }

    [Fact]
    public void SerializeEnabledTools_ThenParse_PreservesFlags()
    {
        var expected = new EnabledTools(Catalog: true, Leads: false, Faq: true, Handoff: false);

        var actual = BotConfigJsonMapper.ParseEnabledTools(
            BotConfigJsonMapper.SerializeEnabledTools(expected));

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void SerializeBusinessHours_ThenParse_PreservesSchedule()
    {
        var expected = BotConfigJsonMapper.ParseBusinessHours(QuitoHours);

        var actual = BotConfigJsonMapper.ParseBusinessHours(
            BotConfigJsonMapper.SerializeBusinessHours(expected));

        Assert.Equal(expected.TimeZoneId, actual.TimeZoneId);
        Assert.Equal(expected.Mode, actual.Mode);
        Assert.Equal(expected.OutOfHoursMessage, actual.OutOfHoursMessage);
        Assert.Equal(expected.Days, actual.Days);
    }
}
