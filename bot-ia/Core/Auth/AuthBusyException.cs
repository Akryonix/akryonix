namespace Akryonix.BotIa.Core.Auth;

/// <summary>La verificación de contraseñas está saturada; la solicitud debe reintentarse luego.</summary>
public sealed class AuthBusyException() : Exception("La verificación de credenciales está saturada.");
