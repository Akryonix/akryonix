namespace Akryonix.BotIa.Core.Catalog;

/// <summary>Se lanza cuando un producto no cumple las reglas de validaciÃ³n.</summary>
public sealed class ProductValidationException(string message) : Exception(message);
