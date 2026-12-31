using System.Globalization;
using System.Text.RegularExpressions;

namespace Akryonix.BotIa.Core.Orders;

/// <summary>
/// Interpreta de forma estricta la salida del modelo de IA como acciones de pedido. Cualquier desviación de la
/// gramática (texto libre, códigos desconocidos, cantidades fuera de rango, artículos repetidos o inexistentes)
/// rechaza la respuesta completa. Nunca se aceptan precios, totales, estados ni pagos desde el modelo.
/// </summary>
public static partial class CommercialIntentParser
{
    [GeneratedRegex(@"^ORDER_(ADD|SET)(?: #([1-9][0-9]{0,11}))?((?: ITEM:[1-9][0-9]{0,3} x(?:0|[1-9][0-9]{0,3}))+)$", RegexOptions.CultureInvariant)]
    private static partial Regex MutationLine();

    [GeneratedRegex(@"^ORDER_(SHOW|DISCARD|CONFIRM)$", RegexOptions.CultureInvariant)]
    private static partial Regex SimpleLine();

    [GeneratedRegex(@"^ORDER_(STATUS|CANCEL)(?: #([1-9][0-9]{0,11}))?$", RegexOptions.CultureInvariant)]
    private static partial Regex TargetLine();

    [GeneratedRegex(@"ITEM:([1-9][0-9]{0,3}) x([0-9]{1,4})", RegexOptions.CultureInvariant)]
    private static partial Regex ItemToken();

    /// <summary>Indica si la salida parece una acción de pedido (para distinguirla de los códigos clásicos).</summary>
    public static bool LooksLikeOrderAction(string? output) =>
        output is not null && output.StartsWith("ORDER_", StringComparison.Ordinal);

    /// <summary>
    /// Convierte la salida en una intención válida o <c>null</c>. <paramref name="resolveItem"/> traduce un código
    /// <c>ITEM:n</c> al producto del catálogo del backend (nulo si no existe).
    /// </summary>
    public static CommercialIntent? TryParse(string? output, Func<string, Guid?> resolveItem)
    {
        ArgumentNullException.ThrowIfNull(resolveItem);
        if (string.IsNullOrWhiteSpace(output) || output.Length > 600)
        {
            return null;
        }

        output = output.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (output.Any(c => char.IsControl(c) && c != '\n'))
        {
            return null;
        }

        var lines = output.Trim().Split('\n');
        if (lines.Length is 0 or > OrderLimits.MaxStepsPerTurn)
        {
            return null;
        }

        var steps = new List<OrderIntent>();
        foreach (var raw in lines)
        {
            var step = ParseLine(raw.Trim(), resolveItem);
            if (step is null)
            {
                return null;
            }

            steps.Add(step);
        }

        return IsCoherent(steps) ? new CommercialIntent(steps) : null;
    }

    private static OrderIntent? ParseLine(string line, Func<string, Guid?> resolveItem)
    {
        var mutation = MutationLine().Match(line);
        if (mutation.Success)
        {
            var kind = mutation.Groups[1].Value == "ADD" ? OrderIntentKind.Add : OrderIntentKind.Set;
            long? number = mutation.Groups[2].Success ? ParseNumber(mutation.Groups[2].Value) : null;
            var lines = ParseItems(mutation.Groups[3].Value, kind, resolveItem);
            return lines is null ? null : new OrderIntent(kind, number, lines);
        }

        var simple = SimpleLine().Match(line);
        if (simple.Success)
        {
            var kind = simple.Groups[1].Value switch
            {
                "SHOW" => OrderIntentKind.Show,
                "DISCARD" => OrderIntentKind.Discard,
                _ => OrderIntentKind.Confirm,
            };
            return new OrderIntent(kind, null, []);
        }

        var target = TargetLine().Match(line);
        if (target.Success)
        {
            var kind = target.Groups[1].Value == "STATUS" ? OrderIntentKind.Status : OrderIntentKind.Cancel;
            long? number = target.Groups[2].Success ? ParseNumber(target.Groups[2].Value) : null;
            return new OrderIntent(kind, number, []);
        }

        return null;
    }

    private static long ParseNumber(string digits) => long.Parse(digits, CultureInfo.InvariantCulture);

    private static List<OrderLineRequest>? ParseItems(string tokens, OrderIntentKind kind, Func<string, Guid?> resolveItem)
    {
        var requests = new List<OrderLineRequest>();
        var seen = new HashSet<Guid>();
        foreach (Match token in ItemToken().Matches(tokens))
        {
            var quantity = int.Parse(token.Groups[2].Value, CultureInfo.InvariantCulture);
            if (quantity > OrderLimits.MaxQuantityPerLine || (kind == OrderIntentKind.Add && quantity < 1))
            {
                return null;
            }

            var productId = resolveItem("ITEM:" + token.Groups[1].Value);
            if (productId is null || !seen.Add(productId.Value))
            {
                return null;
            }

            requests.Add(new OrderLineRequest(productId.Value, quantity));
        }

        return requests.Count is >= 1 and <= OrderLimits.MaxItemsPerStep ? requests : null;
    }

    /// <summary>Un turno es una sola acción no mutante o varias mutaciones sobre el mismo destino.</summary>
    private static bool IsCoherent(List<OrderIntent> steps)
    {
        static bool IsMutation(OrderIntent step) => step.Kind is OrderIntentKind.Add or OrderIntentKind.Set;

        if (steps.Count == 1)
        {
            return true;
        }

        return steps.All(IsMutation) && steps.Select(step => step.OrderNumber).Distinct().Count() == 1;
    }
}
