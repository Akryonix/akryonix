namespace Akryonix.BotIa.Core.Auth;

/// <summary>Indica que un dato de autenticación no cumple las reglas del dominio. Nunca incluye secretos.</summary>
public sealed class AuthValidationException(string message) : Exception(message);
