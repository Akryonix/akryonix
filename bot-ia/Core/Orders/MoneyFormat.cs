using System.Globalization;

namespace Akryonix.BotIa.Core.Orders;

/// <summary>Formato de dinero en centavos enteros (nunca <c>double</c>/<c>float</c>).</summary>
public static class MoneyFormat
{
    /// <summary>Devuelve, por ejemplo, <c>USD 3.05</c>.</summary>
    public static string Format(string? currency, long cents) =>
        string.Create(CultureInfo.InvariantCulture, $"{currency} {cents / 100}.{cents % 100:00}").TrimStart();
}
