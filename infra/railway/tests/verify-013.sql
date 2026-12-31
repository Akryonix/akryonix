BEGIN;
-- Datos y ledger tras avanzar 012 -> 013: nada previo cambia y el ledger suma solo la entrada 013.
DO $verify$
BEGIN
    IF (SELECT count(*) FROM akryonix_applied_sql) <> 14
       OR (SELECT count(*) FROM akryonix_applied_sql WHERE applied_at = '2026-01-01 UTC') <> 4
       OR NOT EXISTS (SELECT FROM akryonix_applied_sql
           WHERE file_name = 'migrations/013_orders_and_inventory.sql' AND applied_at IS NOT NULL)
       OR NOT EXISTS (SELECT FROM webhook_events WHERE id = '50000000-0000-0000-0000-000000000001'
           AND payload = '{"update_id":42}' AND telegram_update_id = 42)
       OR NOT EXISTS (SELECT FROM products WHERE id = '30000000-0000-0000-0000-000000000001'
           AND item_type = 'service' AND price_cents = 2900 AND stock_quantity = 0)
       OR NOT EXISTS (SELECT FROM products WHERE id = '30000000-0000-0000-0000-000000000002'
           AND item_type = 'product' AND price_cents = 1200 AND stock_quantity = 5)
       OR NOT EXISTS (SELECT FROM users AS u JOIN auth_accounts AS a ON a.id = u.account_id
           WHERE u.id = '20000000-0000-0000-0000-000000000001' AND a.email_normalized = 'owner@sample.test')
       OR EXISTS (SELECT FROM orders) OR EXISTS (SELECT FROM order_items) OR EXISTS (SELECT FROM inventory_movements) THEN
        RAISE EXCEPTION 'No se conservaron correctamente los datos o el ledger tras la migración 013.';
    END IF;
END
$verify$;

-- Estructura de seguridad: RLS, política única, propietario, claves foráneas compuestas y restricciones.
DO $verify$
DECLARE
    expected_constraints text[] := ARRAY['uq_orders_tenant_id', 'uq_orders_tenant_number', 'fk_orders_channel',
        'fk_orders_contact', 'ck_orders_status', 'ck_orders_total', 'ck_orders_state', 'uq_order_items_product',
        'fk_order_items_order', 'fk_order_items_product', 'ck_order_items_quantity', 'ck_order_items_price',
        'uq_inventory_movements_operation', 'fk_inventory_movements_order', 'fk_inventory_movements_product',
        'ck_inventory_movements_reason', 'ck_inventory_movements_delta', 'ck_inventory_movements_stock',
        'uq_products_tenant_id'];
BEGIN
    IF EXISTS (
        SELECT FROM pg_class AS c
        WHERE c.oid = ANY(ARRAY['orders'::regclass, 'order_items'::regclass, 'inventory_movements'::regclass])
          AND (NOT c.relrowsecurity OR c.relowner <> to_regrole('akryonix_owner')
              OR (SELECT count(*) FROM pg_policy WHERE polrelid = c.oid AND polname = 'tenant_isolation_policy') <> 1
              OR (SELECT count(*) FROM pg_policy WHERE polrelid = c.oid) <> 1)
    ) THEN
        RAISE EXCEPTION 'RLS, política o propietario de pedidos e inventario incorrectos.';
    END IF;
    IF (SELECT count(*) FROM pg_constraint WHERE conname = ANY(expected_constraints)) <> cardinality(expected_constraints)
       OR NOT EXISTS (SELECT FROM pg_constraint WHERE conname = 'fk_order_items_product' AND confdeltype = 'r'
           AND cardinality(conkey) = 2)
       OR NOT EXISTS (SELECT FROM pg_indexes WHERE indexname = 'uq_inventory_movements_cancel')
       OR NOT EXISTS (SELECT FROM pg_indexes WHERE indexname = 'uq_orders_open_draft') THEN
        RAISE EXCEPTION 'Faltan restricciones o índices de la migración 013.';
    END IF;
END
$verify$;

INSERT INTO contacts(id, tenant_id, channel_id, external_user_id) VALUES
    ('70000000-0000-0000-0000-000000000001', '10000000-0000-0000-0000-000000000001',
     '40000000-0000-0000-0000-000000000001', 'cliente-ensayo');
INSERT INTO products(id, tenant_id, name, price_cents, currency, stock_quantity, item_type) VALUES
    ('30000000-0000-0000-0000-000000000003', '10000000-0000-0000-0000-000000000001', 'Pan de ensayo', 305, 'USD', 10, 'product');

SET LOCAL ROLE akryonix_api;
SET LOCAL app.current_tenant = '10000000-0000-0000-0000-000000000001';
DO $verify$
DECLARE
    tenant constant uuid := '10000000-0000-0000-0000-000000000001';
    foreign_tenant constant uuid := '10000000-0000-0000-0000-000000000002';
    product constant uuid := '30000000-0000-0000-0000-000000000003';
    new_order uuid;
    operation constant uuid := '80000000-0000-0000-0000-000000000001';
BEGIN
    INSERT INTO orders (tenant_id, channel_id, contact_id)
    VALUES (tenant, '40000000-0000-0000-0000-000000000001', '70000000-0000-0000-0000-000000000001')
    RETURNING id INTO new_order;
    INSERT INTO order_items (tenant_id, order_id, product_id, item_type, product_name, unit_price_cents, quantity)
    VALUES (tenant, new_order, product, 'product', 'Pan de ensayo', 305, 2);
    UPDATE products SET stock_quantity = stock_quantity - 2 WHERE tenant_id = tenant AND id = product AND stock_quantity - 2 >= 0;
    INSERT INTO inventory_movements (tenant_id, product_id, order_id, operation_id, reason, quantity_delta, stock_after)
    VALUES (tenant, product, new_order, operation, 'order_confirmed', -2, 8);
    UPDATE orders SET status = 'pending_payment', currency = 'USD', total_cents = 610, confirmed_at = now()
    WHERE tenant_id = tenant AND id = new_order;

    IF (SELECT sum(quantity_delta) FROM inventory_movements WHERE tenant_id = tenant) <> -2
       OR (SELECT stock_quantity FROM products WHERE id = product) <> 8
       OR (SELECT line_total_cents FROM order_items WHERE order_id = new_order AND tenant_id = tenant) <> 610 THEN
        RAISE EXCEPTION 'El libro de inventario no cuadra con el stock.';
    END IF;

    -- El libro es append-only para la aplicación.
    BEGIN
        UPDATE inventory_movements SET quantity_delta = -1 WHERE tenant_id = tenant;
        RAISE EXCEPTION 'La aplicación pudo modificar el libro.';
    EXCEPTION WHEN insufficient_privilege THEN NULL;
    END;
    BEGIN
        DELETE FROM inventory_movements WHERE tenant_id = tenant;
        RAISE EXCEPTION 'La aplicación pudo borrar del libro.';
    EXCEPTION WHEN insufficient_privilege THEN NULL;
    END;
    -- La misma operación no se registra dos veces y el stock posterior no puede ser negativo.
    BEGIN
        INSERT INTO inventory_movements (tenant_id, product_id, order_id, operation_id, reason, quantity_delta, stock_after)
        VALUES (tenant, product, new_order, operation, 'order_confirmed', -2, 6);
        RAISE EXCEPTION 'Se aceptó un movimiento duplicado.';
    EXCEPTION WHEN unique_violation THEN NULL;
    END;
    BEGIN
        INSERT INTO inventory_movements (tenant_id, product_id, order_id, operation_id, reason, quantity_delta, stock_after)
        VALUES (tenant, product, new_order, '80000000-0000-0000-0000-000000000002', 'order_modified', -9, -1);
        RAISE EXCEPTION 'Se aceptó un stock negativo.';
    EXCEPTION WHEN check_violation THEN NULL;
    END;
    -- Cantidades inválidas y líneas duplicadas.
    BEGIN
        INSERT INTO order_items (tenant_id, order_id, product_id, item_type, product_name, unit_price_cents, quantity)
        VALUES (tenant, new_order, product, 'product', 'Pan de ensayo', 305, 1);
        RAISE EXCEPTION 'Se aceptó una línea duplicada.';
    EXCEPTION WHEN unique_violation THEN NULL;
    END;
    -- La clasificación no cambia con un pedido pendiente de pago.
    BEGIN
        UPDATE products SET item_type = 'service', stock_quantity = 0 WHERE tenant_id = tenant AND id = product;
        RAISE EXCEPTION 'Se reclasificó un artículo con pedido pendiente.';
    EXCEPTION WHEN SQLSTATE '55006' THEN NULL;
    END;
    -- Aislamiento entre tenants.
    BEGIN
        INSERT INTO orders (tenant_id, channel_id, contact_id)
        VALUES (foreign_tenant, '40000000-0000-0000-0000-000000000001', '70000000-0000-0000-0000-000000000001');
        RAISE EXCEPTION 'RLS permitió escribir pedidos de otro tenant.';
    EXCEPTION WHEN insufficient_privilege THEN NULL;
    END;
    PERFORM set_config('app.current_tenant', foreign_tenant::text, true);
    IF EXISTS (SELECT FROM orders) OR EXISTS (SELECT FROM order_items) OR EXISTS (SELECT FROM inventory_movements) THEN
        RAISE EXCEPTION 'RLS permitió leer pedidos de otro tenant.';
    END IF;
END
$verify$;
RESET ROLE;
ROLLBACK;
