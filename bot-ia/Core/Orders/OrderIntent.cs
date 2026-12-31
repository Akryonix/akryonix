namespace Akryonix.BotIa.Core.Orders;

/// <summary>Cantidad solicitada de un producto ya resuelto contra el catálogo del backend.</summary>
public sealed record OrderLineRequest(Guid ProductId, int Quantity);

/// <summary>Tipo de acción de pedido que la IA puede interpretar.</summary>
public enum OrderIntentKind
{
    /// <summary>Suma unidades.</summary>
    Add,

    /// <summary>Fija la cantidad (cero quita el artículo).</summary>
    Set,

    /// <summary>Muestra el borrador.</summary>
    Show,

    /// <summary>Descarta el borrador.</summary>
    Discard,

    /// <summary>El cliente confirma explícitamente el resumen presentado.</summary>
    Confirm,

    /// <summary>Consulta el estado de pedidos.</summary>
    Status,

    /// <summary>Cancela un pedido confirmado sin pago verificado.</summary>
    Cancel,
}

/// <summary>
/// Acción interpretada por la IA. Es solo una intención: el backend valida y ejecuta (o rechaza) cada paso.
/// <paramref name="OrderNumber"/> apunta a un pedido ya confirmado; sin él, Add/Set operan sobre el borrador.
/// </summary>
public sealed record OrderIntent(OrderIntentKind Kind, long? OrderNumber, IReadOnlyList<OrderLineRequest> Lines);

/// <summary>Conjunto acotado de pasos propuestos por la IA en un turno.</summary>
public sealed record CommercialIntent(IReadOnlyList<OrderIntent> Steps);
