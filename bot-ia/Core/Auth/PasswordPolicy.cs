namespace Akryonix.BotIa.Core.Auth;

/// <summary>
/// Política de contraseñas (NIST SP 800-63B): longitud mínima, sin reglas arbitrarias de composición y sin
/// truncamiento. Se cuenta cada unidad UTF-16 de la cadena recibida.
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 15;

    public const int MaxLength = 256;

    /// <summary>Valida la contraseña y lanza <see cref="AuthValidationException"/> sin incluir su valor.</summary>
    public static void Validate(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinLength)
        {
            throw new AuthValidationException($"La contraseña debe tener al menos {MinLength} caracteres.");
        }

        if (password.Length > MaxLength)
        {
            throw new AuthValidationException($"La contraseña no puede superar {MaxLength} caracteres.");
        }
    }

    public static bool IsAcceptable(string? password) =>
        !string.IsNullOrEmpty(password) && password.Length is >= MinLength and <= MaxLength;
}
