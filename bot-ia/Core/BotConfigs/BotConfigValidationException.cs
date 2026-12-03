namespace Akryonix.BotIa.Core.BotConfigs;

/// <summary>
/// Se lanza cuando la configuración de un bot no cumple las reglas de negocio
/// (zona horaria inválida, rangos de horas mal formados, etc.).
/// </summary>
public sealed class BotConfigValidationException(string message) : Exception(message);
