namespace Akryonix.BotIa.Core.Catalog;

/// <summary>Clasificaciones canónicas de los elementos del catálogo.</summary>
public static class ProductItemTypes
{
    public const string Product = "product";

    public const string Service = "service";

    public static bool IsValid(string value) =>
        string.Equals(value, Product, StringComparison.Ordinal) ||
        string.Equals(value, Service, StringComparison.Ordinal);
}
