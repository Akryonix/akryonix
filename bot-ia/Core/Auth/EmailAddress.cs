using System.Text.RegularExpressions;

namespace Akryonix.BotIa.Core.Auth;

/// <summary>
/// Correo electrónico normalizado (sin espacios laterales y en minúsculas ASCII). Es la clave de identidad
/// de una cuenta global; solo admite el mismo formato ASCII que valida la base de datos.
/// </summary>
public sealed partial record EmailAddress
{
    public const int MaxLength = 255;

    private EmailAddress(string value) => Value = value;

    /// <summary>Correo normalizado.</summary>
    public string Value { get; }

    public static EmailAddress Parse(string? value)
    {
        if (!TryParse(value, out var email))
        {
            throw new AuthValidationException("El correo electrónico no es válido.");
        }

        return email!;
    }

    public static bool TryParse(string? value, out EmailAddress? email)
    {
        email = null;
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxLength || !Format().IsMatch(trimmed))
        {
            return false;
        }

        email = new EmailAddress(trimmed.ToLowerInvariant());
        return true;
    }

    public override string ToString() => Value;

    [GeneratedRegex(@"^[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex Format();
}
