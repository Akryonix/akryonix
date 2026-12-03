namespace Akryonix.BotIa.Core.BotConfigs;

/// <summary>
/// Horario de atención del bot (columna <c>bot_configs.business_hours</c>).
/// Un JSON vacío (<c>{}</c>) equivale a <see cref="AlwaysOpen"/>: atiende 24/7.
/// </summary>
public sealed class BusinessHours
{
    private static readonly IReadOnlyDictionary<DayOfWeek, IReadOnlyList<TimeRange>> NoDays =
        new Dictionary<DayOfWeek, IReadOnlyList<TimeRange>>();

    /// <summary>Sin horario configurado: el bot atiende 24/7.</summary>
    public static BusinessHours AlwaysOpen { get; } =
        new(isAlwaysOpen: true, timeZone: null, BusinessHoursMode.HandoffOnly, NoDays, outOfHoursMessage: null);

    public bool IsAlwaysOpen { get; }

    /// <summary>Identificador IANA de la zona horaria, por ejemplo "America/Guayaquil".</summary>
    public string? TimeZoneId => _timeZone?.Id;

    public BusinessHoursMode Mode { get; }

    /// <summary>Rangos por día. Un día ausente se considera cerrado.</summary>
    public IReadOnlyDictionary<DayOfWeek, IReadOnlyList<TimeRange>> Days { get; }

    public string? OutOfHoursMessage { get; }

    private readonly TimeZoneInfo? _timeZone;

    private BusinessHours(
        bool isAlwaysOpen,
        TimeZoneInfo? timeZone,
        BusinessHoursMode mode,
        IReadOnlyDictionary<DayOfWeek, IReadOnlyList<TimeRange>> days,
        string? outOfHoursMessage)
    {
        IsAlwaysOpen = isAlwaysOpen;
        _timeZone = timeZone;
        Mode = mode;
        Days = days;
        OutOfHoursMessage = outOfHoursMessage;
    }

    /// <summary>
    /// Crea un horario validado.
    /// </summary>
    /// <exception cref="BotConfigValidationException">
    /// Si la zona horaria no existe, no hay mensaje de fuera de horario,
    /// no hay ningún día configurado o hay rangos que se solapan en un mismo día.
    /// </exception>
    public static BusinessHours Create(
        string timeZoneId,
        BusinessHoursMode mode,
        IReadOnlyDictionary<DayOfWeek, IReadOnlyList<TimeRange>> days,
        string outOfHoursMessage)
    {
        ArgumentNullException.ThrowIfNull(days);

        if (string.IsNullOrWhiteSpace(timeZoneId) ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var timeZone))
        {
            throw new BotConfigValidationException(
                $"La zona horaria '{timeZoneId}' no es válida. Use un identificador IANA, por ejemplo 'America/Guayaquil'.");
        }

        if (string.IsNullOrWhiteSpace(outOfHoursMessage))
        {
            throw new BotConfigValidationException("El mensaje de fuera de horario es obligatorio.");
        }

        if (days.Count == 0 || days.Values.All(ranges => ranges.Count == 0))
        {
            throw new BotConfigValidationException(
                "Debe configurar al menos un rango de atención. Para atender 24/7 use un horario vacío.");
        }

        var orderedDays = new Dictionary<DayOfWeek, IReadOnlyList<TimeRange>>();

        foreach (var (day, ranges) in days)
        {
            var ordered = ranges.OrderBy(range => range.Open).ToArray();

            for (var i = 1; i < ordered.Length; i++)
            {
                if (ordered[i - 1].OverlapsWith(ordered[i]))
                {
                    throw new BotConfigValidationException($"Hay rangos que se solapan el día {day}.");
                }
            }

            if (ordered.Length > 0)
            {
                orderedDays[day] = ordered;
            }
        }

        return new BusinessHours(isAlwaysOpen: false, timeZone, mode, orderedDays, outOfHoursMessage);
    }

    /// <summary>
    /// Indica si el negocio está abierto en el instante dado, convertido a su hora local.
    /// </summary>
    public bool IsOpenAt(DateTimeOffset instant)
    {
        if (IsAlwaysOpen)
        {
            return true;
        }

        var localTime = TimeZoneInfo.ConvertTime(instant, _timeZone!);
        var time = TimeOnly.FromTimeSpan(localTime.TimeOfDay);

        return Days.TryGetValue(localTime.DayOfWeek, out var ranges) &&
               ranges.Any(range => range.Contains(time));
    }

    /// <summary>
    /// Decide qué debe hacer el bot en el instante dado según su horario y su modo.
    /// </summary>
    public AvailabilityAction GetActionAt(DateTimeOffset instant)
    {
        if (IsOpenAt(instant))
        {
            return AvailabilityAction.RespondNormally;
        }

        return Mode == BusinessHoursMode.Full
            ? AvailabilityAction.SendOutOfHoursMessage
            : AvailabilityAction.RespondWithoutHandoff;
    }
}
