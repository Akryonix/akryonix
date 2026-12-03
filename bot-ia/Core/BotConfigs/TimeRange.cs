using System.Globalization;

namespace Akryonix.BotIa.Core.BotConfigs;

/// <summary>
/// Rango de atención dentro de un día, en hora local del negocio.
/// La apertura es inclusiva y el cierre exclusivo: 08:00-18:00 incluye 08:00 y excluye 18:00.
/// </summary>
public readonly record struct TimeRange
{
    private const string TimeFormat = "HH:mm";

    public TimeOnly Open { get; }
    public TimeOnly Close { get; }

    private TimeRange(TimeOnly open, TimeOnly close)
    {
        Open = open;
        Close = close;
    }

    public static TimeRange Create(TimeOnly open, TimeOnly close)
    {
        if (open >= close)
        {
            throw new BotConfigValidationException(
                $"La hora de apertura ({open:HH:mm}) debe ser menor que la de cierre ({close:HH:mm}).");
        }

        return new TimeRange(open, close);
    }

    /// <summary>Crea un rango a partir de textos en formato "HH:mm" (24 horas).</summary>
    public static TimeRange Parse(string open, string close) =>
        Create(ParseTime(open, "open"), ParseTime(close, "close"));

    public bool Contains(TimeOnly time) => time >= Open && time < Close;

    public bool OverlapsWith(TimeRange other) => Open < other.Close && other.Open < Close;

    private static TimeOnly ParseTime(string value, string fieldName)
    {
        if (TimeOnly.TryParseExact(value, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            return time;
        }

        throw new BotConfigValidationException(
            $"El valor '{value}' de '{fieldName}' no tiene el formato {TimeFormat}.");
    }
}
