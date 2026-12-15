namespace Akryonix.BotIa.Sandbox.Telegram.Admin;

/// <summary>Cambios estructurados pendientes de confirmación.</summary>
public sealed record ConfigurationChangePlan(
    ProposedBotConfig? Bot,
    IReadOnlyList<ProposedProduct> Products);
