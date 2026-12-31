using Akryonix.BotIa.Core.Commands;
using Akryonix.BotIa.Core.Orders;
using Akryonix.BotIa.Infrastructure.Persistence;
using static Akryonix.BotIa.Infrastructure.Orders.OrderStore;

namespace Akryonix.BotIa.Infrastructure.Orders;

/// <summary>
/// Flujos transaccionales de pedidos. Orden de bloqueo constante: pedido y luego productos por id ascendente.
/// Toda validación de disponibilidad ocurre con los productos bloqueados y antes de escribir, de modo que un
/// rechazo no deja cambios parciales; las escrituras además llevan guardas atómicas contra stock negativo.
/// </summary>
internal static class OrderFlows
{
    /// <summary>Agrega o fija cantidades en el borrador (sin tocar el inventario).</summary>
    internal static async Task<string> ChangeDraftAsync(
        TenantTransaction scope, CommercialRequest request, IReadOnlyList<OrderIntent> steps, CancellationToken ct)
    {
        var draft = await LockDraftAsync(scope, request.TenantId, request.ContactId, ct);
        var current = draft is null
            ? new Dictionary<Guid, LineRow>()
            : await LoadLinesAsync(scope, request.TenantId, draft.Id, ct);

        var desired = ApplySteps(current, steps, out var touched);
        var products = await LoadProductsAsync(scope, request.TenantId, desired.Keys.Union(current.Keys).ToList(), false, ct);

        var problems = new List<StockProblem>();
        foreach (var productId in touched)
        {
            var quantity = desired[productId];
            if (quantity == 0)
            {
                continue;
            }

            if (!products.TryGetValue(productId, out var product) || !product.Active || !product.IsPublishable)
            {
                problems.Add(new StockProblem(product?.Name ?? "Artículo no disponible", quantity, 0, true));
            }
            else if (!product.IsService && quantity > product.Stock)
            {
                problems.Add(new StockProblem(product.Name, quantity, product.Stock, false));
            }
        }

        if (problems.Count > 0)
        {
            return await ProblemsAsync(scope, request, problems, products, OrderMessages.AddFailedHeader, ct);
        }

        var remaining = desired.Where(pair => pair.Value > 0).ToList();
        if (remaining.Count > OrderLimits.MaxLines)
        {
            return OrderMessages.TooManyLines;
        }

        var currencies = remaining.Select(pair => products[pair.Key].Currency).Distinct().ToList();
        if (currencies.Count > 1)
        {
            return OrderMessages.CurrencyMismatch;
        }

        if (remaining.Count == 0)
        {
            if (draft is not null)
            {
                await DeleteOrderAsync(scope, request.TenantId, draft.Id, ct);
            }

            return OrderMessages.EmptyDraft;
        }

        draft ??= await EnsureDraftAsync(scope, request.TenantId, request.ChannelId, request.ContactId, ct);
        foreach (var (productId, quantity) in desired)
        {
            if (quantity == 0)
            {
                await DeleteLineAsync(scope, request.TenantId, draft.Id, productId, ct);
                continue;
            }

            var product = products[productId];
            await UpsertLineAsync(
                scope, request.TenantId, draft.Id,
                new LineRow(productId, product.Name, product.ItemType, product.PriceCents, quantity), ct);
        }

        await RefreshDraftTotalsAsync(scope, request.TenantId, draft.Id, currencies[0], awaiting: true, ct);
        return OrderMessages.DraftSummary(await LoadSnapshotAsync(scope, request.TenantId, draft.Id, ct));
    }

    /// <summary>Muestra el borrador con precios actuales y lo deja pendiente de confirmación.</summary>
    internal static async Task<string> ShowDraftAsync(TenantTransaction scope, CommercialRequest request, CancellationToken ct)
    {
        var draft = await LockDraftAsync(scope, request.TenantId, request.ContactId, ct);
        if (draft is null)
        {
            return OrderMessages.EmptyDraft;
        }

        var refreshed = await RefreshDraftPricesAsync(scope, request, draft, ct);
        return refreshed is null
            ? OrderMessages.EmptyDraft
            : OrderMessages.DraftSummary(refreshed);
    }

    internal static async Task<string> DiscardDraftAsync(TenantTransaction scope, CommercialRequest request, CancellationToken ct)
    {
        var draft = await LockDraftAsync(scope, request.TenantId, request.ContactId, ct);
        if (draft is null)
        {
            return OrderMessages.EmptyDraft;
        }

        await DeleteOrderAsync(scope, request.TenantId, draft.Id, ct);
        return OrderMessages.DraftDiscarded;
    }

    /// <summary>
    /// Confirma el borrador y reserva el inventario de forma atómica: bloquea los productos en orden de id,
    /// verifica todo y solo entonces descuenta. Exige que el resumen esté vigente (mismo total).
    /// </summary>
    internal static async Task<string> ConfirmDraftAsync(TenantTransaction scope, CommercialRequest request, CancellationToken ct)
    {
        var draft = await LockDraftAsync(scope, request.TenantId, request.ContactId, ct);
        if (draft is null || !draft.Awaiting)
        {
            return OrderMessages.NothingToConfirm;
        }

        var lines = await LoadLinesAsync(scope, request.TenantId, draft.Id, ct);
        if (lines.Count == 0)
        {
            return OrderMessages.NothingToConfirm;
        }

        var products = await LoadProductsAsync(scope, request.TenantId, lines.Keys.ToList(), true, ct);
        var problems = new List<StockProblem>();
        foreach (var line in lines.Values)
        {
            if (!products.TryGetValue(line.ProductId, out var product) || !product.Active || !product.IsPublishable)
            {
                problems.Add(new StockProblem(line.Name, line.Quantity, 0, true));
            }
            else if (!product.IsService && line.Quantity > product.Stock)
            {
                problems.Add(new StockProblem(product.Name, line.Quantity, product.Stock, false));
            }
        }

        if (problems.Count > 0)
        {
            return await ProblemsAsync(scope, request, problems, products, OrderMessages.ReservationFailedHeader, ct);
        }

        // El resumen debe seguir vigente línea por línea (precio, clasificación y moneda) y en total:
        // si algo cambió desde que se presentó, se vuelve a presentar sin reservar nada.
        var liveTotal = lines.Values.Sum(line => (long)products[line.ProductId].PriceCents * line.Quantity);
        var staleLine = lines.Values.Any(line =>
            products[line.ProductId].PriceCents != line.UnitPriceCents ||
            products[line.ProductId].ItemType != line.ItemType ||
            products[line.ProductId].Currency != draft.Currency);
        if (staleLine || liveTotal != draft.SummarizedTotal)
        {
            var refreshed = await RefreshDraftPricesAsync(scope, request, draft, ct);
            return refreshed is null ? OrderMessages.EmptyDraft : OrderMessages.PriceChanged(refreshed);
        }

        foreach (var line in lines.Values.OrderBy(line => line.ProductId))
        {
            if (!products[line.ProductId].IsService)
            {
                await ApplyStockAsync(
                    scope, request.TenantId, draft.Id, request.OperationId, line.ProductId,
                    "order_confirmed", -line.Quantity, ct);
            }
        }

        await MarkConfirmedAsync(scope, request.TenantId, draft.Id, request.Now, ct);
        return OrderMessages.Confirmed(await LoadSnapshotAsync(scope, request.TenantId, draft.Id, ct));
    }

    /// <summary>Modifica un pedido confirmado sin pago verificado; ajusta solo la diferencia de inventario.</summary>
    internal static async Task<string> ModifyConfirmedAsync(
        TenantTransaction scope, CommercialRequest request, long number, IReadOnlyList<OrderIntent> steps, CancellationToken ct)
    {
        var order = await LockOrderByNumberAsync(scope, request.TenantId, request.ContactId, number, ct);
        if (order is null)
        {
            return OrderMessages.OrderNotFound;
        }

        if (order.Status != OrderStatus.PendingPayment)
        {
            return order.Status == OrderStatus.Draft
                ? OrderMessages.SpecifyOrderNumber
                : OrderMessages.NotModifiable(order.Number, order.Status);
        }

        var current = await LoadLinesAsync(scope, request.TenantId, order.Id, ct);
        var desired = ApplySteps(current, steps, out var touched);
        var products = await LoadProductsAsync(scope, request.TenantId, desired.Keys.Union(current.Keys).ToList(), true, ct);

        var remaining = desired.Where(pair => pair.Value > 0).ToList();
        if (remaining.Count == 0)
        {
            return OrderMessages.WouldEmptyOrder;
        }

        if (remaining.Count > OrderLimits.MaxLines)
        {
            return OrderMessages.TooManyLines;
        }

        var problems = new List<StockProblem>();
        foreach (var productId in touched)
        {
            var existing = current.GetValueOrDefault(productId);
            var delta = desired[productId] - (existing?.Quantity ?? 0);
            if (delta <= 0)
            {
                continue;
            }

            if (!products.TryGetValue(productId, out var product) || !product.Active || !product.IsPublishable)
            {
                problems.Add(new StockProblem(product?.Name ?? existing?.Name ?? "Artículo no disponible", delta, 0, true));
            }
            else if (!string.Equals(product.Currency, order.Currency, StringComparison.Ordinal))
            {
                return OrderMessages.CurrencyMismatch;
            }
            else if (!product.IsService && delta > product.Stock)
            {
                problems.Add(new StockProblem(product.Name, delta, product.Stock, false));
            }
        }

        if (problems.Count > 0)
        {
            return await ProblemsAsync(scope, request, problems, products, OrderMessages.ChangeFailedHeader, ct);
        }

        foreach (var productId in desired.Keys.OrderBy(id => id))
        {
            var existing = current.GetValueOrDefault(productId);
            var quantity = desired[productId];
            var delta = quantity - (existing?.Quantity ?? 0);
            if (delta == 0)
            {
                continue;
            }

            var isService = (existing?.ItemType ?? products[productId].ItemType) == "service";
            if (!isService)
            {
                await ApplyStockAsync(
                    scope, request.TenantId, order.Id, request.OperationId, productId, "order_modified", -delta, ct);
            }

            if (quantity == 0)
            {
                await DeleteLineAsync(scope, request.TenantId, order.Id, productId, ct);
            }
            else
            {
                // Las líneas existentes conservan el precio acordado; las nuevas usan el precio actual.
                var line = existing is null
                    ? new LineRow(productId, products[productId].Name, products[productId].ItemType, products[productId].PriceCents, quantity)
                    : existing with { Quantity = quantity };
                await UpsertLineAsync(scope, request.TenantId, order.Id, line, ct);
            }
        }

        await UpdateTotalAsync(scope, request.TenantId, order.Id, ct);
        return OrderMessages.Modified(await LoadSnapshotAsync(scope, request.TenantId, order.Id, ct));
    }

    /// <summary>Cancela un pedido sin pago verificado y devuelve exactamente lo que el libro registra como reservado.</summary>
    internal static async Task<string> CancelAsync(
        TenantTransaction scope, CommercialRequest request, long? number, CancellationToken ct)
    {
        OrderRow? order;
        if (number is { } requested)
        {
            order = await LockOrderByNumberAsync(scope, request.TenantId, request.ContactId, requested, ct);
            if (order is null)
            {
                return OrderMessages.OrderNotFound;
            }
        }
        else
        {
            var pending = await ListOrdersAsync(scope, request.TenantId, request.ContactId, "pending_payment", 6, ct);
            if (pending.Count == 0)
            {
                var hasDraft = await LockDraftAsync(scope, request.TenantId, request.ContactId, ct) is not null;
                return hasDraft ? await DiscardDraftAsync(scope, request, ct) : OrderMessages.NoPendingOrders;
            }

            if (pending.Count > 1)
            {
                return OrderMessages.AmbiguousOrder(pending);
            }

            order = await LockOrderByNumberAsync(scope, request.TenantId, request.ContactId, pending[0].Number, ct);
            if (order is null)
            {
                return OrderMessages.OrderNotFound;
            }
        }

        if (order.Status == OrderStatus.Draft)
        {
            await DeleteOrderAsync(scope, request.TenantId, order.Id, ct);
            return OrderMessages.DraftDiscarded;
        }

        if (order.Status != OrderStatus.PendingPayment)
        {
            return OrderMessages.NotModifiable(order.Number, order.Status);
        }

        var reserved = await LoadReservedAsync(scope, request.TenantId, order.Id, ct);
        await LoadProductsAsync(scope, request.TenantId, reserved.Keys.ToList(), true, ct);
        foreach (var (productId, quantity) in reserved.OrderBy(pair => pair.Key))
        {
            await ApplyStockAsync(
                scope, request.TenantId, order.Id, request.OperationId, productId, "order_cancelled", quantity, ct);
        }

        await MarkCancelledAsync(scope, request.TenantId, order.Id, request.Now, ct);
        return OrderMessages.Cancelled(await LoadSnapshotAsync(scope, request.TenantId, order.Id, ct));
    }

    internal static async Task<string> StatusAsync(
        TenantTransaction scope, CommercialRequest request, long? number, CancellationToken ct)
    {
        if (number is null)
        {
            return CommandMessages.Orders(
                await ListOrdersAsync(scope, request.TenantId, request.ContactId, null, 5, ct));
        }

        var order = await LockOrderByNumberAsync(scope, request.TenantId, request.ContactId, number.Value, ct);
        return order is null
            ? OrderMessages.OrderNotFound
            : OrderMessages.Detail(await LoadSnapshotAsync(scope, request.TenantId, order.Id, ct));
    }

    /// <summary>Aplica los pasos en orden sobre las cantidades actuales y devuelve el estado deseado.</summary>
    private static Dictionary<Guid, int> ApplySteps(
        Dictionary<Guid, LineRow> current, IReadOnlyList<OrderIntent> steps, out HashSet<Guid> touched)
    {
        var desired = current.ToDictionary(pair => pair.Key, pair => pair.Value.Quantity);
        touched = [];
        foreach (var step in steps)
        {
            foreach (var line in step.Lines)
            {
                touched.Add(line.ProductId);
                var existing = desired.GetValueOrDefault(line.ProductId);
                desired[line.ProductId] = step.Kind == OrderIntentKind.Add
                    ? (int)Math.Min((long)existing + line.Quantity, OrderLimits.MaxQuantityPerLine)
                    : line.Quantity;
            }
        }

        return desired;
    }

    /// <summary>Actualiza precios del borrador con los vigentes y lo deja pendiente de confirmación.</summary>
    private static async Task<OrderSnapshot?> RefreshDraftPricesAsync(
        TenantTransaction scope, CommercialRequest request, OrderRow draft, CancellationToken ct)
    {
        var lines = await LoadLinesAsync(scope, request.TenantId, draft.Id, ct);
        var products = await LoadProductsAsync(scope, request.TenantId, lines.Keys.ToList(), false, ct);
        foreach (var line in lines.Values)
        {
            if (products.TryGetValue(line.ProductId, out var product) && product.Active && product.IsPublishable)
            {
                await UpsertLineAsync(
                    scope, request.TenantId, draft.Id,
                    new LineRow(line.ProductId, product.Name, product.ItemType, product.PriceCents, line.Quantity), ct);
            }
        }

        var currencies = lines.Keys.Where(products.ContainsKey).Select(id => products[id].Currency).Distinct().ToList();
        if (lines.Count == 0 || currencies.Count != 1)
        {
            await DeleteOrderAsync(scope, request.TenantId, draft.Id, ct);
            return null;
        }

        await RefreshDraftTotalsAsync(scope, request.TenantId, draft.Id, currencies[0], awaiting: true, ct);
        return await LoadSnapshotAsync(scope, request.TenantId, draft.Id, ct);
    }

    private static async Task<string> ProblemsAsync(
        TenantTransaction scope,
        CommercialRequest request,
        List<StockProblem> problems,
        Dictionary<Guid, ProductRow> products,
        string header,
        CancellationToken ct)
    {
        var preferredType = products.Values.FirstOrDefault()?.ItemType ?? "product";
        var alternatives = await LoadAlternativesAsync(scope, request.TenantId, products.Keys.ToList(), preferredType, ct);
        return OrderMessages.StockProblems(problems, alternatives, header);
    }
}
