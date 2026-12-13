using System.Text.Json;
using Akryonix.BotIa.Core.BotConfigs;

namespace Akryonix.BotIa.Infrastructure.BotConfigs;

/// <summary>
/// Convierte los JSONB de <c>bot_configs</c> en los modelos de Core.
/// La base solo exige que sean objetos; aquí se valida su estructura (AGENTS.md §6.4 y §6.5).
/// Cualquier error se informa con <see cref="BotConfigValidationException"/>.
/// </summary>
public static class BotConfigJsonMapper
{
    private static readonly IReadOnlyDictionary<string, DayOfWeek> DayNames =
        new Dictionary<string, DayOfWeek>(StringComparer.Ordinal)
        {
            ["monday"] = DayOfWeek.Monday,
            ["tuesday"] = DayOfWeek.Tuesday,
            ["wednesday"] = DayOfWeek.Wednesday,
            ["thursday"] = DayOfWeek.Thursday,
            ["friday"] = DayOfWeek.Friday,
            ["saturday"] = DayOfWeek.Saturday,
            ["sunday"] = DayOfWeek.Sunday,
        };

    /// <summary>Lee <c>enabled_tools</c>. Una clave ausente se considera deshabilitada.</summary>
    public static EnabledTools ParseEnabledTools(string json)
    {
        using var document = ParseObject(json, "enabled_tools");

        var flags = new Dictionary<string, bool>();

        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new BotConfigValidationException(
                    $"enabled_tools.{property.Name} debe ser true o false.");
            }

            flags[property.Name] = property.Value.GetBoolean();
        }

        return EnabledTools.FromFlags(flags);
    }

    /// <summary>Escribe <c>enabled_tools</c> con las claves acordadas.</summary>
    public static string SerializeEnabledTools(EnabledTools tools)
    {
        ArgumentNullException.ThrowIfNull(tools);

        return JsonSerializer.Serialize(new Dictionary<string, bool>
        {
            [EnabledTools.CatalogKey] = tools.Catalog,
            [EnabledTools.LeadsKey] = tools.Leads,
            [EnabledTools.FaqKey] = tools.Faq,
            [EnabledTools.HandoffKey] = tools.Handoff,
        });
    }

    /// <summary>Lee <c>business_hours</c>. Un objeto vacío (<c>{}</c>) significa atender 24/7.</summary>
    public static BusinessHours ParseBusinessHours(string json)
    {
        using var document = ParseObject(json, "business_hours");
        var root = document.RootElement;

        if (!root.EnumerateObject().Any())
        {
            return BusinessHours.AlwaysOpen;
        }

        var timeZone = GetRequiredString(root, "time_zone", "business_hours");
        var mode = root.TryGetProperty("mode", out var modeElement)
            ? ParseMode(modeElement)
            : BusinessHoursMode.HandoffOnly;
        var outOfHoursMessage = GetRequiredString(root, "out_of_hours_message", "business_hours");

        if (!root.TryGetProperty("days", out var daysElement) || daysElement.ValueKind != JsonValueKind.Object)
        {
            throw new BotConfigValidationException("business_hours.days es obligatorio y debe ser un objeto.");
        }

        var days = new Dictionary<DayOfWeek, IReadOnlyList<TimeRange>>();

        foreach (var day in daysElement.EnumerateObject())
        {
            if (!DayNames.TryGetValue(day.Name, out var dayOfWeek))
            {
                throw new BotConfigValidationException(
                    $"El día '{day.Name}' no es válido. Use monday, tuesday, wednesday, thursday, friday, saturday o sunday.");
            }

            if (day.Value.ValueKind != JsonValueKind.Array)
            {
                throw new BotConfigValidationException($"business_hours.days.{day.Name} debe ser una lista de rangos.");
            }

            var path = $"business_hours.days.{day.Name}";
            var ranges = new List<TimeRange>();

            foreach (var range in day.Value.EnumerateArray())
            {
                if (range.ValueKind != JsonValueKind.Object)
                {
                    throw new BotConfigValidationException($"Cada rango de {path} debe ser un objeto con open y close.");
                }

                ranges.Add(TimeRange.Parse(
                    GetRequiredString(range, "open", path),
                    GetRequiredString(range, "close", path)));
            }

            days[dayOfWeek] = ranges;
        }

        return BusinessHours.Create(timeZone, mode, days, outOfHoursMessage);
    }

    /// <summary>Escribe <c>business_hours</c> con la estructura acordada.</summary>
    public static string SerializeBusinessHours(BusinessHours hours)
    {
        ArgumentNullException.ThrowIfNull(hours);

        if (hours.IsAlwaysOpen)
        {
            return "{}";
        }

        var days = new Dictionary<string, object>();
        foreach (var (day, ranges) in hours.Days)
        {
            days[ToDayName(day)] = ranges
                .Select(range => (object)new Dictionary<string, string>
                {
                    ["open"] = range.Open.ToString("HH:mm"),
                    ["close"] = range.Close.ToString("HH:mm"),
                })
                .ToArray();
        }

        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["time_zone"] = hours.TimeZoneId,
            ["mode"] = hours.Mode == BusinessHoursMode.Full ? "full" : "handoff_only",
            ["days"] = days,
            ["out_of_hours_message"] = hours.OutOfHoursMessage,
        });
    }

    private static BusinessHoursMode ParseMode(JsonElement element) =>
        element.ValueKind == JsonValueKind.String
            ? element.GetString() switch
            {
                "handoff_only" => BusinessHoursMode.HandoffOnly,
                "full" => BusinessHoursMode.Full,
                var other => throw new BotConfigValidationException(
                    $"business_hours.mode '{other}' no es válido. Use handoff_only o full."),
            }
            : throw new BotConfigValidationException("business_hours.mode debe ser texto.");

    private static string GetRequiredString(JsonElement element, string name, string path)
    {
        if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString()!;
        }

        throw new BotConfigValidationException($"{path}.{name} es obligatorio y debe ser texto.");
    }

    private static string ToDayName(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "monday",
        DayOfWeek.Tuesday => "tuesday",
        DayOfWeek.Wednesday => "wednesday",
        DayOfWeek.Thursday => "thursday",
        DayOfWeek.Friday => "friday",
        DayOfWeek.Saturday => "saturday",
        DayOfWeek.Sunday => "sunday",
        _ => throw new ArgumentOutOfRangeException(nameof(day), day, null),
    };

    private static JsonDocument ParseObject(string json, string column)
    {
        ArgumentNullException.ThrowIfNull(json);

        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new BotConfigValidationException($"{column} no es un JSON válido: {exception.Message}");
        }

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            throw new BotConfigValidationException($"{column} debe ser un objeto JSON.");
        }

        return document;
    }
}
