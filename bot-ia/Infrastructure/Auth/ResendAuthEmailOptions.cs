using System.Globalization;
using System.Net.Mail;

namespace Akryonix.BotIa.Infrastructure.Auth;

/// <summary>Configuración validada del remitente transaccional.</summary>
public sealed class ResendAuthEmailOptions
{
    private ResendAuthEmailOptions(string from, Uri verificationUrl, Uri resetPasswordUrl, TimeSpan timeout, string apiKey)
    {
        From = from;
        VerificationUrl = verificationUrl;
        ResetPasswordUrl = resetPasswordUrl;
        Timeout = timeout;
        ApiKey = apiKey;
    }

    internal string From { get; }
    internal Uri VerificationUrl { get; }
    internal Uri ResetPasswordUrl { get; }
    internal TimeSpan Timeout { get; }
    internal string ApiKey { get; }

    /// <summary>Devuelve una configuración utilizable o null si está deshabilitada o no es válida.</summary>
    public static ResendAuthEmailOptions? Create(
        string? enabled, string? provider, string? from, string? verificationUrl, string? resetPasswordUrl,
        string? timeoutSeconds, string? apiKey)
    {
        if (!bool.TryParse(enabled, out var isEnabled) || !isEnabled
            || !string.Equals(provider ?? "resend", "resend", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(from) || from.Length > 320 || from.Any(char.IsControl)
            || !MailAddress.TryCreate(from, out var sender) || !sender.Host.Contains('.')
            || !int.TryParse(timeoutSeconds ?? "10", NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds is < 1 or > 30
            || apiKey is null || apiKey.Length is < 4 or > 256 || !apiKey.StartsWith("re_", StringComparison.Ordinal)
            || apiKey.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '_' and not '-')
            || TrustedUrl(verificationUrl) is not { } verification || TrustedUrl(resetPasswordUrl) is not { } reset)
        {
            return null;
        }

        return new ResendAuthEmailOptions(sender.ToString(), verification, reset, TimeSpan.FromSeconds(seconds), apiKey);
    }

    private static Uri? TrustedUrl(string? value) =>
        value is not null && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.IsWellFormedOriginalString() && uri.Scheme == Uri.UriSchemeHttps
        && uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.')
        && !value.Contains('@') && !value.Contains('?') && !value.Contains('#') ? uri : null;
}
