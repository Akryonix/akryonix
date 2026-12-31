using Akryonix.BotIa.Core.Commands;
using Akryonix.BotIa.Core.Orders;
using Akryonix.BotIa.Infrastructure.Persistence;

namespace Akryonix.BotIa.Infrastructure.Orders;

/// <summary>
/// Ejecuta comandos y acciones de pedido dentro de la transacción que cierra el procesamiento de un mensaje.
/// Cada efecto (borrador, pedido, inventario) y el texto de respuesta salen de lo que esa misma transacción
/// confirma, de modo que nunca se informa una operación que no se persistió. No invoca al modelo de IA.
/// Los datos de precio, stock y estado vienen siempre de PostgreSQL; el modelo solo propone intenciones.
/// </summary>
public sealed class CommercialExecutor(TelegramAdminAllowlist? adminAllowlist = null)
{
    private const int OrderListLimit = 10;

    private readonly TelegramAdminAllowlist admins = adminAllowlist ?? TelegramAdminAllowlist.Empty;

    /// <summary>Ejecuta la solicitud y devuelve el texto de respuesta para el cliente.</summary>
    internal async Task<string> ExecuteAsync(TenantTransaction scope, CommercialRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(request);

        if (request.Command is not null)
        {
            return await ExecuteCommandAsync(scope, request, request.Command, ct);
        }

        if (request.Intent is null)
        {
            throw new ArgumentException("La solicitud no contiene un comando ni una intención.", nameof(request));
        }

        return request.CatalogEnabled
            ? await ExecuteIntentAsync(scope, request, request.Intent, ct)
            : OrderMessages.OrdersUnavailable;
    }

    private async Task<string> ExecuteCommandAsync(
        TenantTransaction scope, CommercialRequest request, TelegramCommand command, CancellationToken ct)
    {
        var isAdmin = admins.IsAuthorized(request.TenantId, request.ChannelId, request.SenderId);
        switch (command.Kind)
        {
            case TelegramCommandKind.Start:
                return CommandMessages.Start;
            case TelegramCommandKind.Help:
                return isAdmin ? CommandMessages.Help + "\n/admin — resumen del negocio (solo lectura)" : CommandMessages.Help;
            case TelegramCommandKind.Catalog:
                return request.CatalogEnabled
                    ? CommandMessages.Catalog(await OrderStore.LoadCatalogAsync(scope, request.TenantId, null, ct))
                    : CommandMessages.CatalogUnavailable;
            case TelegramCommandKind.Stock:
                return request.CatalogEnabled
                    ? CommandMessages.Stock(
                        await OrderStore.LoadCatalogAsync(scope, request.TenantId, command.Argument, ct), command.Argument)
                    : CommandMessages.CatalogUnavailable;
            case TelegramCommandKind.Orders:
                return CommandMessages.Orders(
                    await OrderStore.ListOrdersAsync(scope, request.TenantId, request.ContactId, null, OrderListLimit, ct));
            case TelegramCommandKind.Admin when isAdmin:
                return CommandMessages.Admin(
                    await OrderStore.LoadAdminSummaryAsync(scope, request.TenantId, request.Now, ct));
            default:
                // /admin sin autorización responde igual que un comando desconocido: no revela que existe.
                return CommandMessages.Unknown;
        }
    }

    private static async Task<string> ExecuteIntentAsync(
        TenantTransaction scope, CommercialRequest request, CommercialIntent intent, CancellationToken ct)
    {
        var first = intent.Steps[0];
        if (first.Kind is OrderIntentKind.Add or OrderIntentKind.Set)
        {
            if (first.OrderNumber is not { } number)
            {
                return await OrderFlows.ChangeDraftAsync(scope, request, intent.Steps, ct);
            }

            // Modificar un pedido confirmado exige que el cliente nombre ese pedido: la IA sola no basta.
            return CustomerIntentGuard.MentionsOrderNumber(request.CustomerText, number)
                ? await OrderFlows.ModifyConfirmedAsync(scope, request, number, intent.Steps, ct)
                : OrderMessages.ModificationRequired;
        }

        // Efectos sobre inventario: se exige el texto real del cliente, sin importar lo que clasifique la IA.
        if (first.Kind == OrderIntentKind.Confirm && !CustomerIntentGuard.IsExplicitConfirmation(request.CustomerText))
        {
            return OrderMessages.ConfirmationRequired;
        }

        if (first.Kind == OrderIntentKind.Cancel &&
            (!CustomerIntentGuard.ExpressesCancellation(request.CustomerText) ||
                (first.OrderNumber is { } cancelNumber &&
                    !CustomerIntentGuard.MentionsOrderNumber(request.CustomerText, cancelNumber))))
        {
            return OrderMessages.CancellationRequired;
        }

        return first.Kind switch
        {
            OrderIntentKind.Show => await OrderFlows.ShowDraftAsync(scope, request, ct),
            OrderIntentKind.Discard => await OrderFlows.DiscardDraftAsync(scope, request, ct),
            OrderIntentKind.Confirm => await OrderFlows.ConfirmDraftAsync(scope, request, ct),
            OrderIntentKind.Status => await OrderFlows.StatusAsync(scope, request, first.OrderNumber, ct),
            OrderIntentKind.Cancel => await OrderFlows.CancelAsync(scope, request, first.OrderNumber, ct),
            _ => OrderMessages.NotUnderstood,
        };
    }
}
