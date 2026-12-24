using System.Text.Json;
using System.Text.Json.Serialization;

namespace Akryonix.BotIa.Core.Auth;

/// <summary>
/// Valor opaco de credencial ya derivado (nunca una contraseña en texto plano). No se imprime ni se serializa:
/// <see cref="ToString"/> está redactado y cualquier intento de serializarlo con System.Text.Json falla.
/// </summary>
[JsonConverter(typeof(PasswordHashJsonConverter))]
public sealed class PasswordHash
{
    public const int MaxLength = 1024;

    private readonly string value;

    private PasswordHash(string value) => this.value = value;

    public static PasswordHash FromOpaque(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxLength || value.Any(char.IsWhiteSpace))
        {
            throw new AuthValidationException("El valor de credencial no es válido.");
        }

        return new PasswordHash(value);
    }

    /// <summary>Entrega el valor opaco únicamente a la capa de persistencia o verificación.</summary>
    public string Reveal() => value;

    public override string ToString() => "[credencial oculta]";

    public override bool Equals(object? obj) => obj is PasswordHash other && string.Equals(value, other.value, StringComparison.Ordinal);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(value);
}

internal sealed class PasswordHashJsonConverter : JsonConverter<PasswordHash>
{
    public override PasswordHash Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        throw new NotSupportedException("Una credencial no puede deserializarse.");

    public override void Write(Utf8JsonWriter writer, PasswordHash value, JsonSerializerOptions options) =>
        throw new NotSupportedException("Una credencial no puede serializarse.");
}
