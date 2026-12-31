namespace Akryonix.BotIa.Core.Orders;

/// <summary>Artículo que no puede surtirse en la cantidad pedida.</summary>
public sealed record StockProblem(string Name, int Requested, int Available, bool Inactive);

/// <summary>Alternativa disponible ofrecida cuando falta inventario.</summary>
public sealed record StockAlternative(string Name, string Currency, int UnitPriceCents, int Available, bool IsService);
