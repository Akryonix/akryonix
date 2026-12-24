namespace Akryonix.BotIa.Api.Auth;

/// <summary>Falta configuración obligatoria de autenticación: la operación falla cerrada (HTTP 503).</summary>
public sealed class AuthConfigurationException(string message) : Exception(message);
