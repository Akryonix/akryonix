namespace Akryonix.BotIa.Core.Catalog;

/// <summary>Indica que un producto entra en conflicto con otro del mismo tenant.</summary>
public sealed class ProductConflictException(string message) : Exception(message);
