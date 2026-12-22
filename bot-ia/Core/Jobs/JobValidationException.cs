namespace Akryonix.BotIa.Core.Jobs;

/// <summary>Indica que los datos de un job no cumplen las reglas de la cola.</summary>
public sealed class JobValidationException(string message) : Exception(message);
