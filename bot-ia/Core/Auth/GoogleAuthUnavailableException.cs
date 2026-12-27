namespace Akryonix.BotIa.Core.Auth;

/// <summary>Google no está habilitado, está mal configurado o no se pudieron obtener sus claves: falla cerrada (503).</summary>
public sealed class GoogleAuthUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);
