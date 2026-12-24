using System.Globalization;
using System.Text;

namespace Akryonix.BotIa.Core.Auth;

/// <summary>Genera identificadores de negocio únicos y válidos a partir de su nombre.</summary>
public static class BusinessSlug
{
    /// <summary>Combina el nombre normalizado con un sufijo aleatorio para evitar colisiones.</summary>
    public static string Create(string businessName, string randomSuffix)
    {
        var builder = new StringBuilder();
        foreach (var character in businessName.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            var lower = char.ToLowerInvariant(character);
            if (char.IsAsciiLetterOrDigit(lower))
            {
                builder.Append(lower);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var stem = builder.ToString().Trim('-');
        if (stem.Length > 60)
        {
            stem = stem[..60].Trim('-');
        }

        return stem.Length == 0 ? $"negocio-{randomSuffix}" : $"{stem}-{randomSuffix}";
    }
}
