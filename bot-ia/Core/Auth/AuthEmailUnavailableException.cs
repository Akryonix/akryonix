namespace Akryonix.BotIa.Core.Auth;

/// <summary>No hay un proveedor de correo configurado o este no está disponible: la función falla cerrada.</summary>
public sealed class AuthEmailUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);
