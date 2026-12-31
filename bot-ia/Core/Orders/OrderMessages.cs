using System.Globalization;
using System.Text;

namespace Akryonix.BotIa.Core.Orders;

/// <summary>
/// Textos al cliente construidos solo después de que el backend confirma el resultado real de cada operación.
/// Nunca afirman pagos verificados: el pago se revisa manualmente (<c>ACR-DEC-004</c>).
/// </summary>
public static class OrderMessages
{
    /// <summary>Longitud máxima de un mensaje (límite de Telegram: 4096).</summary>
    public const int MaxLength = 3900;

    /// <summary>Sin catálogo no hay pedidos posibles.</summary>
    public const string OrdersUnavailable =
        "En este momento no puedo tomar pedidos por este canal. Consulta directamente con el negocio.";

    /// <summary>El modelo no pudo identificar con certeza los artículos o la acción.</summary>
    public const string NotUnderstood =
        "No pude identificar con certeza qué artículos y cantidades quieres. ¿Puedes indicarlos de nuevo?";

    /// <summary>No hay borrador.</summary>
    public const string EmptyDraft = "Tu pedido está vacío. Dime qué productos o servicios quieres y cuántas unidades.";

    /// <summary>No hay un borrador pendiente de confirmación.</summary>
    public const string NothingToConfirm =
        "No tienes un pedido pendiente de confirmación. Dime qué quieres y te muestro el resumen primero.";

    /// <summary>La IA propuso confirmar pero el cliente no confirmó de forma explícita.</summary>
    public const string ConfirmationRequired =
        "Para reservar tu pedido necesito tu confirmación explícita del resumen. Responde «confirmo» si todo está bien. No reservé nada.";

    /// <summary>La IA propuso cancelar pero el cliente no lo pidió de forma explícita.</summary>
    public const string CancellationRequired =
        "Para cancelar un pedido necesito una petición explícita, por ejemplo «cancelar pedido #12». No cancelé nada.";

    /// <summary>La IA propuso modificar un pedido confirmado sin que el cliente lo nombrara.</summary>
    public const string ModificationRequired =
        "Para cambiar un pedido ya confirmado indícame su número, por ejemplo «pedido #12: agrega 2 unidades». No modifiqué nada.";

    /// <summary>Borrador descartado.</summary>
    public const string DraftDiscarded = "Descarté tu borrador. No se reservó ni se cobró nada.";

    /// <summary>Pedido inexistente o ajeno (misma respuesta: no revela pedidos de otros).</summary>
    public const string OrderNotFound = "No encontré ese pedido entre tus pedidos.";

    /// <summary>No hay pedidos confirmados.</summary>
    public const string NoPendingOrders = "No tienes pedidos confirmados pendientes de pago.";

    /// <summary>Una mutación de pedido confirmado no incluye número y el cliente no tiene exactamente uno.</summary>
    public const string SpecifyOrderNumber =
        "Para modificar un pedido ya confirmado indícame su número (por ejemplo, «pedido #12»). Usa /pedidos para verlos.";

    /// <summary>Un pedido no puede quedarse sin artículos.</summary>
    public const string WouldEmptyOrder =
        "Ese cambio dejaría el pedido sin artículos. Si quieres cancelarlo, dímelo y lo cancelo.";

    /// <summary>Se superó el máximo de líneas.</summary>
    public static readonly string TooManyLines =
        string.Create(CultureInfo.InvariantCulture, $"Un pedido admite hasta {OrderLimits.MaxLines} artículos distintos.");

    /// <summary>Se mezclarían monedas.</summary>
    public const string CurrencyMismatch =
        "Ese artículo se vende en otra moneda y no puede combinarse con tu pedido. Haz un pedido por separado.";

    /// <summary>Resumen del borrador con la pregunta de confirmación.</summary>
    public static string DraftSummary(OrderSnapshot draft, string? note = null)
    {
        var text = new StringBuilder();
        if (note is not null)
        {
            text.Append(note).Append("\n\n");
        }

        text.Append("Resumen de tu pedido (borrador)\n");
        AppendLines(text, draft);
        text.Append("\nTotal: ").Append(MoneyFormat.Format(draft.Currency, draft.TotalCents));
        text.Append("\nTodavía no está confirmado ni reservado. ¿Quieres agregar algo más? ")
            .Append("Si todo está bien, responde «confirmo» y lo registro.");
        return Limit(text.ToString());
    }

    /// <summary>Pedido confirmado: inventario reservado y pago pendiente de verificación manual.</summary>
    public static string Confirmed(OrderSnapshot order)
    {
        var text = new StringBuilder();
        text.Append(string.Create(CultureInfo.InvariantCulture, $"Pedido #{order.Number} confirmado y registrado.\n"));
        AppendLines(text, order);
        text.Append("\nTotal: ").Append(MoneyFormat.Format(order.Currency, order.TotalCents));
        text.Append("\nEstado: pendiente de verificación de pago. El pago aún NO está verificado; el negocio lo revisará ")
            .Append("manualmente. Mientras tanto puedes modificar o cancelar este pedido.");
        return Limit(text.ToString());
    }

    /// <summary>Pedido confirmado modificado.</summary>
    public static string Modified(OrderSnapshot order)
    {
        var text = new StringBuilder();
        text.Append(string.Create(CultureInfo.InvariantCulture, $"Pedido #{order.Number} actualizado.\n"));
        AppendLines(text, order);
        text.Append("\nNuevo total: ").Append(MoneyFormat.Format(order.Currency, order.TotalCents));
        text.Append("\nEstado: pendiente de verificación de pago.");
        return Limit(text.ToString());
    }

    /// <summary>Pedido cancelado y unidades devueltas al inventario.</summary>
    public static string Cancelled(OrderSnapshot order) =>
        string.Create(CultureInfo.InvariantCulture,
            $"Pedido #{order.Number} cancelado. Las unidades reservadas volvieron al inventario disponible.");

    /// <summary>El pedido ya no admite el cambio solicitado.</summary>
    public static string NotModifiable(long number, OrderStatus status) =>
        string.Create(CultureInfo.InvariantCulture,
            $"El pedido #{number} está en estado «{StatusLabel(status)}» y ya no puede modificarse ni cancelarse por aquí.");

    /// <summary>El precio cambió desde el resumen: debe presentarse de nuevo.</summary>
    public static string PriceChanged(OrderSnapshot draft) =>
        DraftSummary(draft, "Los precios cambiaron desde el resumen anterior, así que no confirmé el pedido.");

    /// <summary>Varios pedidos cancelables y ninguno indicado.</summary>
    public static string AmbiguousOrder(IReadOnlyList<OrderListItem> candidates)
    {
        var text = new StringBuilder("Tienes varios pedidos pendientes. Indícame cuál (por ejemplo, «pedido #12»):");
        foreach (var candidate in candidates)
        {
            text.Append('\n').Append(OrderLine(candidate));
        }

        return Limit(text.ToString());
    }

    /// <summary>Detalle de un pedido.</summary>
    public static string Detail(OrderSnapshot order)
    {
        var text = new StringBuilder();
        text.Append(string.Create(CultureInfo.InvariantCulture, $"Pedido #{order.Number}: {StatusLabel(order.Status)}\n"));
        AppendLines(text, order);
        text.Append("\nTotal: ").Append(MoneyFormat.Format(order.Currency, order.TotalCents));
        if (order.Status == OrderStatus.PendingPayment)
        {
            text.Append("\nEl pago aún no está verificado; el negocio lo revisará manualmente.");
        }

        return Limit(text.ToString());
    }

    /// <summary>Línea de listado de pedidos.</summary>
    public static string OrderLine(OrderListItem order) =>
        string.Create(CultureInfo.InvariantCulture,
            $"• #{order.Number} · {StatusLabel(order.Status)} · {MoneyFormat.Format(order.Currency, order.TotalCents)} · {order.ItemCount} artículos · {order.CreatedAt:yyyy-MM-dd}");

    /// <summary>Etiqueta en español del estado.</summary>
    public static string StatusLabel(OrderStatus status) => status switch
    {
        OrderStatus.Draft => "Borrador sin reservar",
        OrderStatus.PendingPayment => "Pendiente de verificación de pago",
        _ => "Cancelado",
    };

    /// <summary>Encabezado cuando no se pudo reservar el pedido.</summary>
    public const string ReservationFailedHeader =
        "No pude reservar tu pedido porque no hay unidades suficientes. No se reservó nada ni se cambió el inventario.";

    /// <summary>Encabezado cuando un cambio a un pedido confirmado no es posible.</summary>
    public const string ChangeFailedHeader = "No hay unidades suficientes para ese cambio. Tu pedido no cambió.";

    /// <summary>Encabezado cuando no se pudo agregar al borrador.</summary>
    public const string AddFailedHeader = "No pude agregar esos artículos a tu pedido. Tu borrador no cambió.";

    /// <summary>Faltan unidades o hay artículos no disponibles: no se cambió nada.</summary>
    public static string StockProblems(
        IReadOnlyList<StockProblem> problems,
        IReadOnlyList<StockAlternative> alternatives,
        string header)
    {
        var text = new StringBuilder(header).Append('\n');
        foreach (var problem in problems)
        {
            text.Append(problem.Inactive || problem.Available <= 0
                ? $"• {problem.Name}: no está disponible\n"
                : string.Create(CultureInfo.InvariantCulture,
                    $"• {problem.Name}: pediste {problem.Requested} y hay {problem.Available} disponibles\n"));
        }

        if (alternatives.Count > 0)
        {
            text.Append("Alternativas disponibles:");
            foreach (var alternative in alternatives)
            {
                text.Append("\n• ").Append(alternative.Name).Append(" · ")
                    .Append(MoneyFormat.Format(alternative.Currency, alternative.UnitPriceCents)).Append(" · ")
                    .Append(alternative.IsService
                        ? "Servicio"
                        : string.Create(CultureInfo.InvariantCulture, $"{alternative.Available} disponibles"));
            }
        }

        return Limit(text.ToString().TrimEnd());
    }

    private static void AppendLines(StringBuilder text, OrderSnapshot order)
    {
        foreach (var line in order.Lines)
        {
            text.Append(string.Create(CultureInfo.InvariantCulture,
                $"• {line.Quantity} × {line.Name} — {MoneyFormat.Format(order.Currency, line.LineTotalCents)}\n"));
        }
    }

    private static string Limit(string text) =>
        text.Length <= MaxLength ? text : text[..(MaxLength - 1)] + "…";
}
