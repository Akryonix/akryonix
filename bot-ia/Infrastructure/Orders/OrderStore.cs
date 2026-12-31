using Akryonix.BotIa.Core.Commands;
using Akryonix.BotIa.Core.Orders;
using Akryonix.BotIa.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Akryonix.BotIa.Infrastructure.Orders;

/// <summary>Acceso SQL de pedidos e inventario dentro de una <see cref="TenantTransaction"/>. Filtra siempre por tenant.</summary>
internal static class OrderStore
{
    internal sealed record ProductRow(
        Guid Id, string Name, int PriceCents, string Currency, string ItemType, int Stock, bool Active)
    {
        public bool IsService => ItemType == "service";

        public bool IsPublishable => Currency is { Length: 3 } && Currency.All(c => c is >= 'A' and <= 'Z') && PriceCents >= 0;
    }

    internal sealed record OrderRow(Guid Id, long Number, OrderStatus Status, string? Currency, bool Awaiting, long? SummarizedTotal);

    internal sealed record LineRow(Guid ProductId, string Name, string ItemType, int UnitPriceCents, int Quantity);

    private const string ProductColumns = "id, name, price_cents, currency, item_type, stock_quantity, is_active";

    private static ProductRow ReadProduct(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3),
        reader.GetString(4), reader.GetInt32(5), reader.GetBoolean(6));

    internal static OrderStatus ParseStatus(string status) => status switch
    {
        "draft" => OrderStatus.Draft,
        "pending_payment" => OrderStatus.PendingPayment,
        "cancelled" => OrderStatus.Cancelled,
        _ => throw new InvalidOperationException("Estado de pedido desconocido."),
    };

    /// <summary>Lee productos; con <paramref name="lock"/> los bloquea en orden determinista de id (anti-deadlock).</summary>
    internal static async Task<Dictionary<Guid, ProductRow>> LoadProductsAsync(
        TenantTransaction scope, Guid tenantId, IReadOnlyCollection<Guid> ids, bool @lock, CancellationToken ct)
    {
        var rows = new Dictionary<Guid, ProductRow>();
        if (ids.Count == 0)
        {
            return rows;
        }

        await using var command = scope.CreateCommand(
            $"SELECT {ProductColumns} FROM products WHERE tenant_id = @t AND id = ANY(@ids) ORDER BY id" +
            (@lock ? " FOR UPDATE" : string.Empty));
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("ids", ids.ToArray());
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var row = ReadProduct(reader);
            rows[row.Id] = row;
        }

        return rows;
    }

    internal static async Task<List<CatalogEntry>> LoadCatalogAsync(
        TenantTransaction scope, Guid tenantId, string? filter, CancellationToken ct)
    {
        await using var command = scope.CreateCommand("""
            SELECT name, currency, price_cents, item_type, stock_quantity
            FROM products
            WHERE tenant_id = @t AND is_active
              AND currency ~ '^[A-Z]{3}$' AND price_cents >= 0
              AND (@f::text IS NULL OR name ILIKE '%' || @f || '%' ESCAPE '\')
            ORDER BY name, id
            LIMIT 200
            """);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.Add(new NpgsqlParameter("f", NpgsqlDbType.Text)
        {
            Value = filter is null ? DBNull.Value : EscapeLike(filter),
        });
        var entries = new List<CatalogEntry>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            entries.Add(new CatalogEntry(
                reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3), reader.GetInt32(4)));
        }

        return entries;
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    /// <summary>Alternativas con unidades (o servicios) distintas de los artículos con problema.</summary>
    internal static async Task<List<StockAlternative>> LoadAlternativesAsync(
        TenantTransaction scope, Guid tenantId, IReadOnlyCollection<Guid> exclude, string preferredType, CancellationToken ct)
    {
        await using var command = scope.CreateCommand("""
            SELECT name, currency, price_cents, stock_quantity, item_type
            FROM products
            WHERE tenant_id = @t AND is_active AND id <> ALL(@exclude)
              AND currency ~ '^[A-Z]{3}$' AND price_cents >= 0
              AND (item_type = 'service' OR stock_quantity > 0)
            ORDER BY (item_type = @type) DESC, stock_quantity DESC, name, id
            LIMIT 3
            """);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("exclude", exclude.ToArray());
        command.Parameters.AddWithValue("type", preferredType);
        var alternatives = new List<StockAlternative>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            alternatives.Add(new StockAlternative(
                reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetString(4) == "service"));
        }

        return alternatives;
    }

    /// <summary>Borrador del contacto, bloqueado; <c>null</c> si no existe.</summary>
    internal static Task<OrderRow?> LockDraftAsync(TenantTransaction scope, Guid tenantId, Guid contactId, CancellationToken ct) =>
        LockOrderAsync(scope, "status = 'draft' AND contact_id = @c", tenantId, contactId, null, ct);

    /// <summary>Pedido por número del propio contacto, bloqueado; <c>null</c> si no existe o es de otro.</summary>
    internal static Task<OrderRow?> LockOrderByNumberAsync(
        TenantTransaction scope, Guid tenantId, Guid contactId, long number, CancellationToken ct) =>
        LockOrderAsync(scope, "order_number = @n AND contact_id = @c", tenantId, contactId, number, ct);

    private static async Task<OrderRow?> LockOrderAsync(
        TenantTransaction scope, string predicate, Guid tenantId, Guid contactId, long? number, CancellationToken ct)
    {
        await using var command = scope.CreateCommand($"""
            SELECT id, order_number, status, currency, awaiting_confirmation, summarized_total_cents
            FROM orders
            WHERE tenant_id = @t AND {predicate}
            FOR UPDATE
            """);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("c", contactId);
        if (number is not null)
        {
            command.Parameters.AddWithValue("n", number.Value);
        }

        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new OrderRow(
                reader.GetGuid(0), reader.GetInt64(1), ParseStatus(reader.GetString(2)),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetBoolean(4),
                reader.IsDBNull(5) ? null : reader.GetInt64(5))
            : null;
    }

    /// <summary>Crea el borrador del contacto (o devuelve el existente si otra operación lo creó antes).</summary>
    internal static async Task<OrderRow> EnsureDraftAsync(
        TenantTransaction scope, Guid tenantId, Guid channelId, Guid contactId, CancellationToken ct)
    {
        await using (var insert = scope.CreateCommand("""
            INSERT INTO orders (tenant_id, channel_id, contact_id, status)
            VALUES (@t, @ch, @c, 'draft')
            ON CONFLICT (tenant_id, contact_id) WHERE status = 'draft' DO NOTHING
            """))
        {
            insert.Parameters.AddWithValue("t", tenantId);
            insert.Parameters.AddWithValue("ch", channelId);
            insert.Parameters.AddWithValue("c", contactId);
            await insert.ExecuteNonQueryAsync(ct);
        }

        return await LockDraftAsync(scope, tenantId, contactId, ct)
            ?? throw new InvalidOperationException("No se pudo crear ni localizar el borrador.");
    }

    internal static async Task<Dictionary<Guid, LineRow>> LoadLinesAsync(
        TenantTransaction scope, Guid tenantId, Guid orderId, CancellationToken ct)
    {
        await using var command = scope.CreateCommand("""
            SELECT product_id, product_name, item_type, unit_price_cents, quantity
            FROM order_items
            WHERE tenant_id = @t AND order_id = @o
            ORDER BY created_at, id
            """);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("o", orderId);
        var lines = new Dictionary<Guid, LineRow>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var line = new LineRow(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), reader.GetInt32(4));
            lines[line.ProductId] = line;
        }

        return lines;
    }

    internal static async Task UpsertLineAsync(
        TenantTransaction scope, Guid tenantId, Guid orderId, LineRow line, CancellationToken ct)
    {
        await using var command = scope.CreateCommand("""
            INSERT INTO order_items (tenant_id, order_id, product_id, item_type, product_name, unit_price_cents, quantity)
            VALUES (@t, @o, @p, @type, @name, @price, @q)
            ON CONFLICT (tenant_id, order_id, product_id) DO UPDATE
            SET item_type = EXCLUDED.item_type, product_name = EXCLUDED.product_name,
                unit_price_cents = EXCLUDED.unit_price_cents, quantity = EXCLUDED.quantity
            """);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("o", orderId);
        command.Parameters.AddWithValue("p", line.ProductId);
        command.Parameters.AddWithValue("type", line.ItemType);
        command.Parameters.AddWithValue("name", line.Name);
        command.Parameters.AddWithValue("price", line.UnitPriceCents);
        command.Parameters.AddWithValue("q", line.Quantity);
        await command.ExecuteNonQueryAsync(ct);
    }

    internal static async Task DeleteLineAsync(
        TenantTransaction scope, Guid tenantId, Guid orderId, Guid productId, CancellationToken ct)
    {
        await using var command = scope.CreateCommand(
            "DELETE FROM order_items WHERE tenant_id = @t AND order_id = @o AND product_id = @p");
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("o", orderId);
        command.Parameters.AddWithValue("p", productId);
        await command.ExecuteNonQueryAsync(ct);
    }

    internal static async Task DeleteOrderAsync(TenantTransaction scope, Guid tenantId, Guid orderId, CancellationToken ct)
    {
        await using var command = scope.CreateCommand("DELETE FROM orders WHERE tenant_id = @t AND id = @o");
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("o", orderId);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Recalcula total y moneda desde las líneas y fija el estado de confirmación pendiente del borrador.</summary>
    internal static async Task RefreshDraftTotalsAsync(
        TenantTransaction scope, Guid tenantId, Guid orderId, string currency, bool awaiting, CancellationToken ct)
    {
        await using var command = scope.CreateCommand("""
            UPDATE orders o
            SET currency = @currency,
                total_cents = s.total,
                awaiting_confirmation = @awaiting,
                summarized_total_cents = CASE WHEN @awaiting THEN s.total ELSE NULL END
            FROM (SELECT COALESCE(SUM(line_total_cents), 0) AS total
                  FROM order_items WHERE tenant_id = @t AND order_id = @o) s
            WHERE o.tenant_id = @t AND o.id = @o AND o.status = 'draft'
            """);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("o", orderId);
        command.Parameters.AddWithValue("currency", currency);
        command.Parameters.AddWithValue("awaiting", awaiting);
        await command.ExecuteNonQueryAsync(ct);
    }

    internal static async Task UpdateTotalAsync(TenantTransaction scope, Guid tenantId, Guid orderId, CancellationToken ct)
    {
        await using var command = scope.CreateCommand("""
            UPDATE orders o
            SET total_cents = s.total
            FROM (SELECT COALESCE(SUM(line_total_cents), 0) AS total
                  FROM order_items WHERE tenant_id = @t AND order_id = @o) s
            WHERE o.tenant_id = @t AND o.id = @o
            """);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("o", orderId);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Confirma el borrador: pasa a pendiente de pago. Solo transita desde <c>draft</c>.</summary>
    internal static async Task MarkConfirmedAsync(
        TenantTransaction scope, Guid tenantId, Guid orderId, DateTimeOffset now, CancellationToken ct)
    {
        await using var command = scope.CreateCommand("""
            UPDATE orders o
            SET status = 'pending_payment', awaiting_confirmation = FALSE, summarized_total_cents = NULL,
                confirmed_at = @now, total_cents = s.total
            FROM (SELECT COALESCE(SUM(line_total_cents), 0) AS total
                  FROM order_items WHERE tenant_id = @t AND order_id = @o) s
            WHERE o.tenant_id = @t AND o.id = @o AND o.status = 'draft'
            """);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("o", orderId);
        command.Parameters.AddWithValue("now", now.ToUniversalTime());
        if (await command.ExecuteNonQueryAsync(ct) != 1)
        {
            throw new InvalidOperationException("El pedido ya no era un borrador al confirmarlo.");
        }
    }

    /// <summary>Cancela un pedido pendiente de pago. Solo transita desde <c>pending_payment</c>.</summary>
    internal static async Task MarkCancelledAsync(
        TenantTransaction scope, Guid tenantId, Guid orderId, DateTimeOffset now, CancellationToken ct)
    {
        await using var command = scope.CreateCommand("""
            UPDATE orders SET status = 'cancelled', cancelled_at = @now
            WHERE tenant_id = @t AND id = @o AND status = 'pending_payment'
            """);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("o", orderId);
        command.Parameters.AddWithValue("now", now.ToUniversalTime());
        if (await command.ExecuteNonQueryAsync(ct) != 1)
        {
            throw new InvalidOperationException("El pedido ya no estaba pendiente de pago al cancelarlo.");
        }
    }

    /// <summary>
    /// Cambia el stock de un producto bloqueado por <paramref name="delta"/> (negativo = reserva) con guarda
    /// atómica contra stock negativo y deja la fila del libro de movimientos.
    /// </summary>
    internal static async Task ApplyStockAsync(
        TenantTransaction scope, Guid tenantId, Guid orderId, Guid operationId, Guid productId,
        string reason, int delta, CancellationToken ct)
    {
        int stockAfter;
        await using (var update = scope.CreateCommand("""
            UPDATE products SET stock_quantity = stock_quantity + @delta
            WHERE tenant_id = @t AND id = @p AND item_type = 'product' AND stock_quantity + @delta >= 0
            RETURNING stock_quantity
            """))
        {
            update.Parameters.AddWithValue("t", tenantId);
            update.Parameters.AddWithValue("p", productId);
            update.Parameters.AddWithValue("delta", delta);
            stockAfter = await update.ExecuteScalarAsync(ct) is int value
                ? value
                : throw new InvalidOperationException("El inventario cambió y no alcanza para la operación.");
        }

        await using var movement = scope.CreateCommand("""
            INSERT INTO inventory_movements (tenant_id, product_id, order_id, operation_id, reason, quantity_delta, stock_after)
            VALUES (@t, @p, @o, @op, @reason, @delta, @after)
            """);
        movement.Parameters.AddWithValue("t", tenantId);
        movement.Parameters.AddWithValue("p", productId);
        movement.Parameters.AddWithValue("o", orderId);
        movement.Parameters.AddWithValue("op", operationId);
        movement.Parameters.AddWithValue("reason", reason);
        movement.Parameters.AddWithValue("delta", delta);
        movement.Parameters.AddWithValue("after", stockAfter);
        await movement.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Unidades netas reservadas por el pedido según el libro (lo que debe devolverse al cancelar).</summary>
    internal static async Task<Dictionary<Guid, int>> LoadReservedAsync(
        TenantTransaction scope, Guid tenantId, Guid orderId, CancellationToken ct)
    {
        await using var command = scope.CreateCommand("""
            SELECT product_id, -SUM(quantity_delta)::int
            FROM inventory_movements
            WHERE tenant_id = @t AND order_id = @o
            GROUP BY product_id
            HAVING SUM(quantity_delta) < 0
            """);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("o", orderId);
        var reserved = new Dictionary<Guid, int>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            reserved[reader.GetGuid(0)] = reader.GetInt32(1);
        }

        return reserved;
    }

    internal static async Task<OrderSnapshot> LoadSnapshotAsync(
        TenantTransaction scope, Guid tenantId, Guid orderId, CancellationToken ct)
    {
        await using var header = scope.CreateCommand("""
            SELECT order_number, status, currency, created_at FROM orders WHERE tenant_id = @t AND id = @o
            """);
        header.Parameters.AddWithValue("t", tenantId);
        header.Parameters.AddWithValue("o", orderId);
        long number;
        OrderStatus status;
        string? currency;
        DateTimeOffset createdAt;
        await using (var reader = await header.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct))
            {
                throw new InvalidOperationException("El pedido no existe.");
            }

            number = reader.GetInt64(0);
            status = ParseStatus(reader.GetString(1));
            currency = reader.IsDBNull(2) ? null : reader.GetString(2);
            createdAt = reader.GetFieldValue<DateTimeOffset>(3);
        }

        var lines = (await LoadLinesAsync(scope, tenantId, orderId, ct)).Values
            .Select(line => new OrderLineSnapshot(line.ProductId, line.Name, line.ItemType, line.UnitPriceCents, line.Quantity))
            .ToList();
        return new OrderSnapshot(orderId, number, status, currency, lines, createdAt);
    }

    internal static async Task<List<OrderListItem>> ListOrdersAsync(
        TenantTransaction scope, Guid tenantId, Guid contactId, string? statusFilter, int limit, CancellationToken ct)
    {
        await using var command = scope.CreateCommand("""
            SELECT o.order_number, o.status, o.currency, o.total_cents,
                   (SELECT count(*)::int FROM order_items i WHERE i.tenant_id = o.tenant_id AND i.order_id = o.id),
                   o.created_at
            FROM orders o
            WHERE o.tenant_id = @t AND o.contact_id = @c AND (@status::text IS NULL OR o.status = @status)
            ORDER BY o.created_at DESC, o.order_number DESC
            LIMIT @limit
            """);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("c", contactId);
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Text) { Value = statusFilter is null ? DBNull.Value : statusFilter });
        command.Parameters.AddWithValue("limit", limit);
        var list = new List<OrderListItem>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new OrderListItem(
                reader.GetInt64(0), ParseStatus(reader.GetString(1)), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetInt64(3), reader.GetInt32(4), reader.GetFieldValue<DateTimeOffset>(5)));
        }

        return list;
    }

    /// <summary>Estado del borrador del contacto para informar al modelo (lectura sin bloqueo).</summary>
    internal static async Task<bool> HasPendingConfirmationAsync(
        NpgsqlDataSource dataSource, Guid tenantId, Guid contactId, CancellationToken ct)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, ct);
        await using var command = scope.CreateCommand("""
            SELECT 1 FROM orders
            WHERE tenant_id = @t AND contact_id = @c AND status = 'draft' AND awaiting_confirmation
            """);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("c", contactId);
        return await command.ExecuteScalarAsync(ct) is not null;
    }

    internal static async Task<AdminSummary> LoadAdminSummaryAsync(
        TenantTransaction scope, Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        int pending, today, drafts;
        long pendingTotal;
        string? currency;
        await using (var command = scope.CreateCommand("""
            SELECT
              count(*) FILTER (WHERE status = 'pending_payment')::int,
              COALESCE(sum(total_cents) FILTER (WHERE status = 'pending_payment'), 0)::bigint,
              CASE WHEN count(DISTINCT currency) FILTER (WHERE status = 'pending_payment') = 1
                   THEN min(currency) FILTER (WHERE status = 'pending_payment') END,
              count(*) FILTER (WHERE confirmed_at >= @since)::int,
              count(*) FILTER (WHERE status = 'draft')::int
            FROM orders WHERE tenant_id = @t
            """))
        {
            command.Parameters.AddWithValue("t", tenantId);
            command.Parameters.AddWithValue("since", now.AddHours(-24).ToUniversalTime());
            await using var reader = await command.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            pending = reader.GetInt32(0);
            pendingTotal = reader.GetInt64(1);
            currency = reader.IsDBNull(2) ? null : reader.GetString(2);
            today = reader.GetInt32(3);
            drafts = reader.GetInt32(4);
        }

        var low = new List<CatalogEntry>();
        await using (var command = scope.CreateCommand("""
            SELECT name, currency, price_cents, item_type, stock_quantity
            FROM products
            WHERE tenant_id = @t AND is_active AND item_type = 'product' AND stock_quantity <= 5
            ORDER BY stock_quantity, name, id LIMIT 10
            """))
        {
            command.Parameters.AddWithValue("t", tenantId);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                low.Add(new CatalogEntry(
                    reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3), reader.GetInt32(4)));
            }
        }

        return new AdminSummary(pending, pendingTotal, currency, today, drafts, low);
    }
}
