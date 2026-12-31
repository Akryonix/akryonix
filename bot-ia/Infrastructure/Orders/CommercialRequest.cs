using Akryonix.BotIa.Core.Commands;
using Akryonix.BotIa.Core.Orders;

namespace Akryonix.BotIa.Infrastructure.Orders;

/// <summary>
/// Acción comercial a ejecutar dentro de la transacción de cierre del procesamiento de un mensaje. Exactamente
/// uno de <see cref="Command"/> o <see cref="Intent"/> está presente. <see cref="OperationId"/> identifica la
/// operación idempotente (el registro de procesamiento del mensaje entrante).
/// </summary>
public sealed record CommercialRequest(
    Guid TenantId,
    Guid ChannelId,
    Guid ContactId,
    long SenderId,
    Guid OperationId,
    DateTimeOffset Now,
    bool CatalogEnabled,
    TelegramCommand? Command,
    CommercialIntent? Intent,
    string CustomerText = "");
