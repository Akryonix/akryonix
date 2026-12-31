using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Orders;

namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>
/// Resultado de componer una respuesta comercial: o bien una respuesta final (<see cref="Reply"/>) o bien una
/// intención de pedido (<see cref="Intent"/>) cuyo texto lo construye el backend tras ejecutarla.
/// <see cref="LlmResponse"/> conserva el consumo de la generación.
/// </summary>
public sealed record ComposedCommercial(ComposedReply? Reply, CommercialIntent? Intent, LlmResponse? LlmResponse);
