using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Akryonix.BotIa.Core.Orders;

/// <summary>
/// Verificación determinista del texto real del cliente antes de ejecutar efectos sobre pedidos confirmados o
/// inventario. La clasificación del modelo de IA nunca basta por sí sola: el backend exige que el mensaje del
/// cliente exprese de forma explícita la confirmación, la cancelación o el pedido que se modifica.
/// </summary>
public static partial class CustomerIntentGuard
{
    private const int MaxTextLength = 500;

    private static readonly string[] Negations = ["no", "nunca", "jamas", "ni", "sin", "tampoco"];

    private static readonly string[] Questions = ["puedo", "puede", "podria", "podrian", "como", "cuando", "quiza", "quizas"];

    [GeneratedRegex(@"^(?:(?:si|ok|listo|dale) )?(?:yo )?confirmo(?: (?:el|mi|este|ese) pedido| (?:la|esta) orden)?(?: por favor| gracias)?$")]
    private static partial Regex ExplicitConfirmation();

    /// <summary>
    /// Indica si el texto es una confirmación explícita del resumen vigente («confirmo», «sí, confirmo el pedido»).
    /// Rechaza mensajes ambiguos, negados, con preguntas o con cualquier otro contenido.
    /// </summary>
    public static bool IsExplicitConfirmation(string? text)
    {
        var normalized = Normalize(text);
        return normalized.Length > 0 && !(text ?? string.Empty).Contains('?') && ExplicitConfirmation().IsMatch(normalized);
    }

    /// <summary>
    /// Indica si el texto pide cancelar o anular de forma afirmativa: contiene el verbo, sin negación ni pregunta.
    /// </summary>
    public static bool ExpressesCancellation(string? text)
    {
        var words = Words(text);
        if (words.Count == 0 || (text ?? string.Empty).Contains('?'))
        {
            return false;
        }

        var verb = words.Any(word => word.StartsWith("cancel", StringComparison.Ordinal) ||
            word.StartsWith("anul", StringComparison.Ordinal));
        return verb &&
            !words.Any(word => Negations.Contains(word)) &&
            !words.Any(word => Questions.Contains(word));
    }

    /// <summary>
    /// Indica si el texto nombra el pedido <paramref name="orderNumber"/> como número independiente
    /// (por ejemplo «#12» o «pedido 12») y no es una pregunta.
    /// </summary>
    public static bool MentionsOrderNumber(string? text, long orderNumber)
    {
        if (orderNumber <= 0 || (text ?? string.Empty).Contains('?'))
        {
            return false;
        }

        var wanted = orderNumber.ToString(CultureInfo.InvariantCulture);
        return Words(text).Contains(wanted);
    }

    private static List<string> Words(string? text) =>
        Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();

    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxTextLength)
        {
            return string.Empty;
        }

        var decomposed = text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            builder.Append(char.IsLetterOrDigit(character) ? character : ' ');
        }

        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
