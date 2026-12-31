using Akryonix.BotIa.Core.Orders;

namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>Resultado de interpretar la salida del modelo: texto final del backend o intención de pedido a ejecutar.</summary>
internal sealed record CommercialOutcome(string? Text, CommercialIntent? Intent);
