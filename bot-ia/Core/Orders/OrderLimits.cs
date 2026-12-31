namespace Akryonix.BotIa.Core.Orders;

/// <summary>Límites de seguridad de los pedidos (valores del backend, nunca del modelo de IA).</summary>
public static class OrderLimits
{
    /// <summary>Cantidad máxima por línea de pedido.</summary>
    public const int MaxQuantityPerLine = 1000;

    /// <summary>Líneas máximas por pedido.</summary>
    public const int MaxLines = 20;

    /// <summary>Acciones máximas que la IA puede proponer en un mismo turno.</summary>
    public const int MaxStepsPerTurn = 5;

    /// <summary>Artículos máximos por acción.</summary>
    public const int MaxItemsPerStep = 10;
}
