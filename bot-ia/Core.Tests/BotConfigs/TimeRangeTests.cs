using Akryonix.BotIa.Core.BotConfigs;

namespace Akryonix.BotIa.Core.Tests.BotConfigs;

public class TimeRangeTests
{
    [Fact]
    public void Parse_ValidRange_ReturnsOpenAndClose()
    {
        var range = TimeRange.Parse("08:00", "18:00");

        Assert.Equal(new TimeOnly(8, 0), range.Open);
        Assert.Equal(new TimeOnly(18, 0), range.Close);
    }

    [Theory]
    [InlineData("18:00", "08:00")]
    [InlineData("08:00", "08:00")]
    public void Parse_OpenNotBeforeClose_Throws(string open, string close)
    {
        Assert.Throws<BotConfigValidationException>(() => TimeRange.Parse(open, close));
    }

    [Theory]
    [InlineData("08-00")]
    [InlineData("ocho")]
    [InlineData("25:00")]
    [InlineData("")]
    public void Parse_InvalidFormat_Throws(string open)
    {
        Assert.Throws<BotConfigValidationException>(() => TimeRange.Parse(open, "18:00"));
    }

    [Theory]
    [InlineData(8, 0, true)]    // apertura: incluida
    [InlineData(12, 30, true)]
    [InlineData(17, 59, true)]
    [InlineData(18, 0, false)]  // cierre: excluido
    [InlineData(7, 59, false)]
    public void Contains_RespectsInclusiveOpenAndExclusiveClose(int hour, int minute, bool expected)
    {
        var range = TimeRange.Parse("08:00", "18:00");

        Assert.Equal(expected, range.Contains(new TimeOnly(hour, minute)));
    }

    [Theory]
    [InlineData("08:00", "13:00", "12:00", "15:00", true)]
    [InlineData("08:00", "13:00", "13:00", "18:00", false)] // contiguos: no se solapan
    [InlineData("08:00", "10:00", "14:00", "18:00", false)]
    public void OverlapsWith_DetectsOverlaps(string open1, string close1, string open2, string close2, bool expected)
    {
        var first = TimeRange.Parse(open1, close1);
        var second = TimeRange.Parse(open2, close2);

        Assert.Equal(expected, first.OverlapsWith(second));
    }
}
