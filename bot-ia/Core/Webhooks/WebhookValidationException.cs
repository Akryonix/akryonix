namespace Akryonix.BotIa.Core.Webhooks;

/// <summary>Indica que el cuerpo de un webhook recibido no es válido.</summary>
public sealed class WebhookValidationException(string message) : Exception(message);
