using Akryonix.BotIa.Core.BotConfigs;

namespace Akryonix.BotIa.Core.Tests.BotConfigs;

public class BusinessHoursTests
{
    private const string Quito = "America/Guayaquil";   // UTC-5, sin horario de verano
    private const string Caracas = "America/Caracas";   // UTC-4, sin horario de verano
    private const string Santiago = "America/Santiago"; // UTC-4 en invierno, UTC-3 en verano

    // Fechas de referencia: lunes 7 de diciembre de 2026 y lunes 5 de julio de 2027.
    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    private static BusinessHours WeekdaysEightToSix(string timeZone, BusinessHoursMode mode = BusinessHoursMode.HandoffOnly)
    {
        var range = new[] { TimeRange.Parse("08:00", "18:00") };
        var days = new Dictionary<DayOfWeek, IReadOnlyList<TimeRange>>
        {
            [DayOfWeek.Monday] = range,
            [DayOfWeek.Tuesday] = range,
            [DayOfWeek.Wednesday] = range,
            [DayOfWeek.Thursday] = range,
            [DayOfWeek.Friday] = range,
        };

        return BusinessHours.Create(timeZone, mode, days, "Atendemos de lunes a viernes de 8:00 a 18:00.");
    }

    // ---------- Sin horario (24/7) ----------

    [Fact]
    public void AlwaysOpen_IsOpenAtAnyTime()
    {
        var hours = BusinessHours.AlwaysOpen;

        Assert.True(hours.IsAlwaysOpen);
        Assert.True(hours.IsOpenAt(Utc(2026, 12, 13, 3, 0)));
        Assert.Equal(AvailabilityAction.RespondNormally, hours.GetActionAt(Utc(2026, 12, 13, 3, 0)));
    }

    // ---------- Dentro y fuera de horario ----------

    [Theory]
    [InlineData(13, 0, true)]   // 08:00 en Quito: apertura
    [InlineData(17, 0, true)]   // 12:00 en Quito
    [InlineData(22, 59, true)]  // 17:59 en Quito
    [InlineData(23, 0, false)]  // 18:00 en Quito: cierre
    [InlineData(12, 59, false)] // 07:59 en Quito
    public void IsOpenAt_Quito_RespectsRangeBorders(int utcHour, int utcMinute, bool expected)
    {
        var hours = WeekdaysEightToSix(Quito);

        Assert.Equal(expected, hours.IsOpenAt(Utc(2026, 12, 7, utcHour, utcMinute)));
    }

    [Fact]
    public void IsOpenAt_DayNotConfigured_IsClosed()
    {
        var hours = WeekdaysEightToSix(Quito);

        // Domingo 13 de diciembre, 12:00 en Quito.
        Assert.False(hours.IsOpenAt(Utc(2026, 12, 13, 17, 0)));
    }

    [Fact]
    public void IsOpenAt_UsesLocalDayNotUtcDay()
    {
        var hours = WeekdaysEightToSix(Quito);

        // Lunes 02:00 UTC = domingo 21:00 en Quito: el domingo no está configurado.
        Assert.False(hours.IsOpenAt(Utc(2026, 12, 7, 2, 0)));
    }

    [Fact]
    public void IsOpenAt_SeveralRangesInOneDay()
    {
        var days = new Dictionary<DayOfWeek, IReadOnlyList<TimeRange>>
        {
            [DayOfWeek.Friday] = [TimeRange.Parse("08:00", "13:00"), TimeRange.Parse("14:00", "18:00")]
        };
        var hours = BusinessHours.Create(Quito, BusinessHoursMode.HandoffOnly, days, "Cerrado.");

        // Viernes 11 de diciembre de 2026 en Quito (UTC-5).
        Assert.True(hours.IsOpenAt(Utc(2026, 12, 11, 17, 0)));  // 12:00
        Assert.False(hours.IsOpenAt(Utc(2026, 12, 11, 18, 30))); // 13:30, almuerzo
        Assert.True(hours.IsOpenAt(Utc(2026, 12, 11, 19, 0)));  // 14:00
    }

    // ---------- Zonas horarias: Ecuador, Venezuela y Chile ----------

    [Fact]
    public void IsOpenAt_SameUtcInstant_DependsOnEachBusinessTimeZone()
    {
        // Lunes 7 de diciembre de 2026, 12:30 UTC.
        var instant = Utc(2026, 12, 7, 12, 30);

        Assert.False(WeekdaysEightToSix(Quito).IsOpenAt(instant));   // 07:30 en Quito
        Assert.True(WeekdaysEightToSix(Caracas).IsOpenAt(instant));  // 08:30 en Caracas
        Assert.True(WeekdaysEightToSix(Santiago).IsOpenAt(instant)); // 09:30 en Santiago (verano)
    }

    [Fact]
    public void IsOpenAt_Santiago_AppliesDaylightSavingTime()
    {
        var hours = WeekdaysEightToSix(Santiago);

        // 11:30 UTC un lunes:
        Assert.True(hours.IsOpenAt(Utc(2026, 12, 7, 11, 30)));  // diciembre (UTC-3): 08:30, abierto
        Assert.False(hours.IsOpenAt(Utc(2027, 7, 5, 11, 30)));  // julio (UTC-4): 07:30, cerrado
    }

    // ---------- Modos ----------

    [Fact]
    public void GetActionAt_InsideHours_RespondsNormally()
    {
        var hours = WeekdaysEightToSix(Quito, BusinessHoursMode.Full);

        Assert.Equal(AvailabilityAction.RespondNormally, hours.GetActionAt(Utc(2026, 12, 7, 15, 0)));
    }

    [Fact]
    public void GetActionAt_OutOfHours_HandoffOnly_RespondsWithoutHandoff()
    {
        var hours = WeekdaysEightToSix(Quito, BusinessHoursMode.HandoffOnly);

        Assert.Equal(AvailabilityAction.RespondWithoutHandoff, hours.GetActionAt(Utc(2026, 12, 13, 15, 0)));
    }

    [Fact]
    public void GetActionAt_OutOfHours_Full_SendsOutOfHoursMessage()
    {
        var hours = WeekdaysEightToSix(Quito, BusinessHoursMode.Full);

        Assert.Equal(AvailabilityAction.SendOutOfHoursMessage, hours.GetActionAt(Utc(2026, 12, 13, 15, 0)));
    }

    // ---------- Validación ----------

    [Theory]
    [InlineData("")]
    [InlineData("Quito")]
    [InlineData("America/NoExiste")]
    public void Create_InvalidTimeZone_Throws(string timeZone)
    {
        Assert.Throws<BotConfigValidationException>(() => WeekdaysEightToSix(timeZone));
    }

    [Fact]
    public void Create_WithoutOutOfHoursMessage_Throws()
    {
        var days = new Dictionary<DayOfWeek, IReadOnlyList<TimeRange>>
        {
            [DayOfWeek.Monday] = [TimeRange.Parse("08:00", "18:00")]
        };

        Assert.Throws<BotConfigValidationException>(
            () => BusinessHours.Create(Quito, BusinessHoursMode.HandoffOnly, days, " "));
    }

    [Fact]
    public void Create_WithoutAnyRange_Throws()
    {
        var days = new Dictionary<DayOfWeek, IReadOnlyList<TimeRange>>();

        Assert.Throws<BotConfigValidationException>(
            () => BusinessHours.Create(Quito, BusinessHoursMode.HandoffOnly, days, "Cerrado."));
    }

    [Fact]
    public void Create_OverlappingRangesInOneDay_Throws()
    {
        var days = new Dictionary<DayOfWeek, IReadOnlyList<TimeRange>>
        {
            [DayOfWeek.Monday] = [TimeRange.Parse("08:00", "13:00"), TimeRange.Parse("12:00", "18:00")]
        };

        Assert.Throws<BotConfigValidationException>(
            () => BusinessHours.Create(Quito, BusinessHoursMode.HandoffOnly, days, "Cerrado."));
    }
}
