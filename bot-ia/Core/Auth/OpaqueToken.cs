using System.Security.Cryptography;
using System.Text;

namespace Akryonix.BotIa.Core.Auth;

/// <summary>
/// Token opaco de alta entropía (256 bits). Solo el hash SHA-256 se persiste; el valor en claro se entrega
/// una única vez a su destinatario y nunca se imprime.
/// </summary>
public sealed class OpaqueToken
{
    private readonly string value;

    private OpaqueToken(string value, string hash)
    {
        this.value = value;
        Hash = hash;
    }

    /// <summary>Hash SHA-256 en hexadecimal minúsculo (64 caracteres), el único valor que se almacena.</summary>
    public string Hash { get; }

    public static OpaqueToken Generate()
    {
        var value = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        return new OpaqueToken(value, HashOf(value));
    }

    /// <summary>Entrega el valor en claro solo a su destinatario.</summary>
    public string Reveal() => value;

    /// <summary>Calcula el hash de un token recibido, o <c>null</c> si su formato es imposible.</summary>
    public static string? TryHash(string? received) =>
        string.IsNullOrEmpty(received) || received.Length is < 32 or > 128 || !received.All(IsUrlSafe)
            ? null
            : HashOf(received);

    public override string ToString() => "[token oculto]";

    private static string HashOf(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token)));

    private static bool IsUrlSafe(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_';

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
