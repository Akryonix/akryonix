namespace Akryonix.BotIa.Core.BotConfigs;

/// <summary>
/// Indica que una configuraciÃ³n viola la unicidad de bots activos definida para el piloto.
/// </summary>
public sealed class BotConfigConflictException(string message) : Exception(message);
