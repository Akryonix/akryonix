using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Tests.Auth;

/// <summary>
/// Migración 013 (pedidos e inventario) sobre bases aisladas y desechables: cadena limpia 001-013,
/// actualización poblada 012 -> 013 sin pérdida de datos y restricciones de consistencia e idempotencia.
/// </summary>
[Trait("Category", "Integration")]
public class OrdersMigrationTests(MigrationTemplateFixture fixture) : IClassFixture<MigrationTemplateFixture>
{
    private static readonly string[] Tables = ["orders", "order_items", "inventory_movements"];

    private sealed record Seed(Guid TenantId, Guid ChannelId, Guid ContactId, Guid ProductId);

    private async Task<string> NewDatabaseAsync(int upTo = 13)
    {
        var database = await fixture.CreateDatabaseAsync();
        await AdminDatabase.ApplyMigrationsAsync(database, 9, upTo);
        return database;
    }

    private static async Task<Seed> SeedAsync(string database, int stock = 10)
    {
        var tenant = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var product = Guid.NewGuid();
        await AdminDatabase.ExecuteAsync(database, $"""
            INSERT INTO tenants (id, name, slug, status) VALUES ('{tenant}', 'Negocio', 's-{tenant:N}', 'active');
            INSERT INTO channels (id, tenant_id, channel_type, external_account_id, encrypted_access_token)
                VALUES ('{channel}', '{tenant}', 'telegram', 'c{channel:N}', 'token');
            INSERT INTO contacts (id, tenant_id, channel_id, external_user_id)
                VALUES ('{contact}', '{tenant}', '{channel}', '1');
            INSERT INTO products (id, tenant_id, name, price_cents, currency, stock_quantity)
                VALUES ('{product}', '{tenant}', 'Pan', 305, 'USD', {stock});
            """);
        return new Seed(tenant, channel, contact, product);
    }

    private static Task<Guid> InsertOrderAsync(string database, Seed seed, string status = "draft") =>
        AdminDatabase.ScalarAsync<Guid>(database, $"""
            INSERT INTO orders (tenant_id, channel_id, contact_id, status, currency, confirmed_at, cancelled_at)
            VALUES (@t, @ch, @c, @status,
                    CASE WHEN @status = 'draft' THEN NULL ELSE 'USD' END,
                    CASE WHEN @status = 'draft' THEN NULL ELSE NOW() END,
                    CASE WHEN @status = 'cancelled' THEN NOW() END)
            RETURNING id
            """, ("t", seed.TenantId), ("ch", seed.ChannelId), ("c", seed.ContactId), ("status", status));

    [Fact]
    public async Task Migrations001To013_OnCleanDatabase_CreateSecureObjects()
    {
        var database = await NewDatabaseAsync();

        foreach (var table in Tables)
        {
            Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database,
                $"SELECT count(*) FROM pg_tables WHERE tablename = '{table}' AND tableowner = 'akryonix_owner' AND rowsecurity"));
            Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database,
                $"SELECT count(*) FROM pg_policies WHERE tablename = '{table}' AND policyname = 'tenant_isolation_policy'"));
            Assert.True(await AdminDatabase.ScalarAsync<bool>(database,
                $"SELECT has_table_privilege('akryonix_app', '{table}', 'SELECT') AND has_table_privilege('akryonix_app', '{table}', 'INSERT')"));
            Assert.False(await AdminDatabase.ScalarAsync<bool>(database,
                $"SELECT has_table_privilege('public', '{table}', 'SELECT')"));
        }

        // El libro es append-only para la aplicación; pedidos y líneas sí se actualizan.
        Assert.False(await AdminDatabase.ScalarAsync<bool>(database,
            "SELECT has_table_privilege('akryonix_app', 'inventory_movements', 'UPDATE') OR has_table_privilege('akryonix_app', 'inventory_movements', 'DELETE')"));
        Assert.True(await AdminDatabase.ScalarAsync<bool>(database,
            "SELECT has_table_privilege('akryonix_app', 'orders', 'UPDATE') AND has_table_privilege('akryonix_app', 'order_items', 'DELETE')"));
        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database,
            "SELECT count(*) FROM pg_constraint WHERE conname = 'uq_products_tenant_id'"));
    }

    [Fact]
    public async Task Migration013_PopulatedUpgrade_PreservesExistingDataAndStartsEmpty()
    {
        var database = await NewDatabaseAsync(upTo: 12);
        var seed = await SeedAsync(database, stock: 7);
        await AdminDatabase.ExecuteAsync(database, $"""
            INSERT INTO products (tenant_id, name, price_cents, currency, stock_quantity, item_type)
            VALUES ('{seed.TenantId}', 'Corte', 1000, 'USD', 0, 'service');
            """);
        var before = await AdminDatabase.ScalarAsync<string>(database,
            "SELECT string_agg(name || ':' || price_cents || ':' || stock_quantity || ':' || item_type, ',' ORDER BY name) FROM products");

        await AdminDatabase.ApplyMigrationsAsync(database, 13, 13);

        Assert.Equal(before, await AdminDatabase.ScalarAsync<string>(database,
            "SELECT string_agg(name || ':' || price_cents || ':' || stock_quantity || ':' || item_type, ',' ORDER BY name) FROM products"));
        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM contacts"));
        foreach (var table in Tables)
        {
            Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, $"SELECT count(*) FROM {table}"));
        }

        // Existen las referencias compuestas necesarias y el esquema funciona sobre los datos previos.
        Assert.NotEqual(Guid.Empty, await InsertOrderAsync(database, seed));
    }

    [Fact]
    public async Task Constraints_EnforceOneDraftPerContact_ValidStatesAndPositiveBoundedQuantities()
    {
        var database = await NewDatabaseAsync();
        var seed = await SeedAsync(database);
        var order = await InsertOrderAsync(database, seed);

        var secondDraft = await Assert.ThrowsAsync<PostgresException>(() => InsertOrderAsync(database, seed));
        var invalidStatus = await Assert.ThrowsAsync<PostgresException>(() => AdminDatabase.ExecuteAsync(database,
            "UPDATE orders SET status = 'paid' WHERE id = @o", ("o", order)));
        var confirmedWithoutDate = await Assert.ThrowsAsync<PostgresException>(() => AdminDatabase.ExecuteAsync(database,
            "UPDATE orders SET status = 'pending_payment' WHERE id = @o", ("o", order)));
        var zeroQuantity = await Assert.ThrowsAsync<PostgresException>(() => AdminDatabase.ExecuteAsync(database,
            "INSERT INTO order_items (tenant_id, order_id, product_id, item_type, product_name, unit_price_cents, quantity) VALUES (@t, @o, @p, 'product', 'Pan', 305, 0)",
            ("t", seed.TenantId), ("o", order), ("p", seed.ProductId)));
        var hugeQuantity = await Assert.ThrowsAsync<PostgresException>(() => AdminDatabase.ExecuteAsync(database,
            "INSERT INTO order_items (tenant_id, order_id, product_id, item_type, product_name, unit_price_cents, quantity) VALUES (@t, @o, @p, 'product', 'Pan', 305, 1001)",
            ("t", seed.TenantId), ("o", order), ("p", seed.ProductId)));
        var negativeStock = await Assert.ThrowsAsync<PostgresException>(() => AdminDatabase.ExecuteAsync(database,
            "UPDATE products SET stock_quantity = -1 WHERE id = @p", ("p", seed.ProductId)));

        Assert.All([secondDraft, invalidStatus, confirmedWithoutDate, zeroQuantity, hugeQuantity, negativeStock], e => Assert.Contains(e.SqlState, new[] { "23505", "23514" }));
        Assert.Equal("23505", secondDraft.SqlState);
    }

    [Fact]
    public async Task Constraints_LinesAndMovementsCannotCrossTenantsOrRepeatOperations()
    {
        var database = await NewDatabaseAsync();
        var seed = await SeedAsync(database);
        var foreign = await SeedAsync(database);
        var order = await InsertOrderAsync(database, seed, "pending_payment");
        await AdminDatabase.ExecuteAsync(database,
            "INSERT INTO order_items (tenant_id, order_id, product_id, item_type, product_name, unit_price_cents, quantity) VALUES (@t, @o, @p, 'product', 'Pan', 305, 2)",
            ("t", seed.TenantId), ("o", order), ("p", seed.ProductId));
        var operation = Guid.NewGuid();
        const string insertMovement = """
            INSERT INTO inventory_movements (tenant_id, product_id, order_id, operation_id, reason, quantity_delta, stock_after)
            VALUES (@t, @p, @o, @op, @reason, @delta, 5)
            """;
        await AdminDatabase.ExecuteAsync(database, insertMovement,
            ("t", seed.TenantId), ("p", seed.ProductId), ("o", order), ("op", operation), ("reason", "order_confirmed"), ("delta", -2));

        // Producto de otro tenant en una línea o movimiento: la FK compuesta lo impide.
        var foreignLine = await Assert.ThrowsAsync<PostgresException>(() => AdminDatabase.ExecuteAsync(database,
            "INSERT INTO order_items (tenant_id, order_id, product_id, item_type, product_name, unit_price_cents, quantity) VALUES (@t, @o, @p, 'product', 'Ajeno', 100, 1)",
            ("t", seed.TenantId), ("o", order), ("p", foreign.ProductId)));
        var foreignMovement = await Assert.ThrowsAsync<PostgresException>(() => AdminDatabase.ExecuteAsync(database, insertMovement,
            ("t", seed.TenantId), ("p", foreign.ProductId), ("o", order), ("op", Guid.NewGuid()), ("reason", "order_modified"), ("delta", -1)));
        // La misma operación no puede registrar dos veces el mismo movimiento.
        var repeated = await Assert.ThrowsAsync<PostgresException>(() => AdminDatabase.ExecuteAsync(database, insertMovement,
            ("t", seed.TenantId), ("p", seed.ProductId), ("o", order), ("op", operation), ("reason", "order_confirmed"), ("delta", -2)));
        // Una devolución por cancelación solo puede existir una vez por pedido y producto.
        await AdminDatabase.ExecuteAsync(database, insertMovement,
            ("t", seed.TenantId), ("p", seed.ProductId), ("o", order), ("op", Guid.NewGuid()), ("reason", "order_cancelled"), ("delta", 2));
        var secondCancel = await Assert.ThrowsAsync<PostgresException>(() => AdminDatabase.ExecuteAsync(database, insertMovement,
            ("t", seed.TenantId), ("p", seed.ProductId), ("o", order), ("op", Guid.NewGuid()), ("reason", "order_cancelled"), ("delta", 2)));
        var zeroDelta = await Assert.ThrowsAsync<PostgresException>(() => AdminDatabase.ExecuteAsync(database, insertMovement,
            ("t", seed.TenantId), ("p", seed.ProductId), ("o", order), ("op", Guid.NewGuid()), ("reason", "order_modified"), ("delta", 0)));

        Assert.Equal("23503", foreignLine.SqlState);
        Assert.Equal("23503", foreignMovement.SqlState);
        Assert.All([repeated, secondCancel], e => Assert.Equal("23505", e.SqlState));
        Assert.Equal("23514", zeroDelta.SqlState);
    }

    [Fact]
    public async Task RowLevelSecurity_HidesOrdersFromOtherTenants_AndAppRoleCannotAlterTheLedger()
    {
        var database = await NewDatabaseAsync();
        var seed = await SeedAsync(database);
        var other = await SeedAsync(database);
        var order = await InsertOrderAsync(database, seed, "pending_payment");
        await AdminDatabase.ExecuteAsync(database,
            "INSERT INTO inventory_movements (tenant_id, product_id, order_id, operation_id, reason, quantity_delta, stock_after) VALUES (@t, @p, @o, @op, 'order_confirmed', -1, 9)",
            ("t", seed.TenantId), ("p", seed.ProductId), ("o", order), ("op", Guid.NewGuid()));

        await using var app = new NpgsqlConnection(AdminDatabase.ApplicationConnectionString(database));
        await app.OpenAsync();
        async Task<long> CountAs(Guid tenant, string table)
        {
            await using var transaction = await app.BeginTransactionAsync();
            await using (var set = new NpgsqlCommand("SELECT set_config('app.current_tenant', @t, true)", app, transaction))
            {
                set.Parameters.AddWithValue("t", tenant.ToString());
                await set.ExecuteNonQueryAsync();
            }

            await using var count = new NpgsqlCommand($"SELECT count(*) FROM {table}", app, transaction);
            return (long)(await count.ExecuteScalarAsync())!;
        }

        Assert.Equal(1, await CountAs(seed.TenantId, "orders"));
        Assert.Equal(0, await CountAs(other.TenantId, "orders"));
        Assert.Equal(1, await CountAs(seed.TenantId, "inventory_movements"));
        Assert.Equal(0, await CountAs(other.TenantId, "inventory_movements"));

        await using var update = new NpgsqlCommand("UPDATE inventory_movements SET quantity_delta = -50", app);
        var denied = await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteNonQueryAsync());
        Assert.Equal("42501", denied.SqlState);
    }
}
