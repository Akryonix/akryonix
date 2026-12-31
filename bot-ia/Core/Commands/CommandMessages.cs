using System.Globalization;
using System.Text;
using Akryonix.BotIa.Core.Catalog;
using Akryonix.BotIa.Core.Orders;

namespace Akryonix.BotIa.Core.Commands;

/// <summary>Textos deterministas de los comandos. Solo muestran datos entregados por el backend.</summary>
public static class CommandMessages
{
    /// <summary>Longitud máxima de un mensaje (límite de Telegram: 4096).</summary>
    public const int MaxLength = 3900;

    /// <summary>Respuesta a /start.</summary>
    public const string Start =
        "¡Hola! Soy el asistente del negocio. Puedo mostrarte el catálogo, el stock y ayudarte a armar un pedido.\n" +
        "Usa /help para ver los comandos.";

    /// <summary>Respuesta a /help.</summary>
    public const string Help =
        "Comandos disponibles:\n" +
        "/catalogo — productos y servicios con precios\n" +
        "/stock — unidades disponibles\n" +
        "/stock <nombre> — unidades de un producto\n" +
        "/pedidos — tus pedidos\n\n" +
        "Para comprar, escríbeme qué necesitas y cuántas unidades; te mostraré un resumen para confirmar.";

    /// <summary>Comando desconocido o no autorizado (misma respuesta: no revela cuáles existen).</summary>
    public const string Unknown = "No reconozco ese comando. Usa /help para ver los disponibles.";

    /// <summary>Catálogo deshabilitado para el bot del canal.</summary>
    public const string CatalogUnavailable = "El catálogo no está disponible en este momento.";

    /// <summary>Catálogo sin artículos publicables.</summary>
    public const string EmptyCatalog = "No hay artículos disponibles en el catálogo por ahora.";

    private const string MoreItems = "Hay más artículos. Usa /stock <nombre> para consultar uno en particular.";

    /// <summary>Texto de /catalogo.</summary>
    public static string Catalog(IReadOnlyList<CatalogEntry> entries) =>
        Listing("Catálogo", entries, entry =>
            $"• {entry.Name} · {MoneyFormat.Format(entry.Currency, entry.PriceCents)} · {Availability(entry)}");

    /// <summary>Texto de /stock (con o sin filtro por nombre).</summary>
    public static string Stock(IReadOnlyList<CatalogEntry> entries, string? filter) =>
        entries.Count == 0 && filter is not null
            ? $"No encontré artículos que coincidan con «{Sanitize(filter)}»."
            : Listing(filter is null ? "Stock disponible" : $"Stock de «{Sanitize(filter)}»", entries,
                entry => $"• {entry.Name} · {Availability(entry)}");

    /// <summary>Texto de /pedidos.</summary>
    public static string Orders(IReadOnlyList<OrderListItem> orders)
    {
        if (orders.Count == 0)
        {
            return "Aún no tienes pedidos.";
        }

        var text = new StringBuilder("Tus pedidos");
        foreach (var order in orders)
        {
            text.Append('\n').Append(OrderMessages.OrderLine(order));
        }

        return text.ToString();
    }

    /// <summary>Texto de /admin (solo lectura).</summary>
    public static string Admin(AdminSummary summary)
    {
        var text = new StringBuilder("Resumen del negocio (solo lectura)\n");
        text.Append(string.Create(CultureInfo.InvariantCulture,
            $"Pedidos pendientes de verificación de pago: {summary.PendingOrders}\n"));
        if (summary.PendingOrders > 0 && summary.PendingCurrency is not null)
        {
            text.Append("Monto pendiente: ").Append(MoneyFormat.Format(summary.PendingCurrency, summary.PendingTotalCents)).Append('\n');
        }

        text.Append(string.Create(CultureInfo.InvariantCulture, $"Pedidos confirmados en las últimas 24 horas: {summary.OrdersToday}\n"));
        text.Append(string.Create(CultureInfo.InvariantCulture, $"Borradores abiertos: {summary.Drafts}"));
        if (summary.LowStock.Count > 0)
        {
            text.Append("\nStock bajo:");
            foreach (var entry in summary.LowStock)
            {
                text.Append("\n• ").Append(entry.Name).Append(" · ").Append(Availability(entry));
            }
        }

        return text.ToString();
    }

    private static string Listing(string title, IReadOnlyList<CatalogEntry> entries, Func<CatalogEntry, string> line)
    {
        if (entries.Count == 0)
        {
            return EmptyCatalog;
        }

        var text = new StringBuilder(title);
        foreach (var entry in entries)
        {
            var rendered = line(entry);
            if (text.Length + rendered.Length > MaxLength)
            {
                text.Append('\n').Append(MoreItems);
                break;
            }

            text.Append('\n').Append(rendered);
        }

        return text.ToString();
    }

    private static string Availability(CatalogEntry entry) =>
        entry.ItemType == ProductItemTypes.Service
            ? "Servicio"
            : entry.Stock > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{entry.Stock} disponibles")
                : "Agotado";

    private static string Sanitize(string value) =>
        new(value.Where(character => !char.IsControl(character) && character is not ('«' or '»')).ToArray());
}
