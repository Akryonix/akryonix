-- =====================================================================
-- Akryonix - Pedidos transaccionales e inventario compartido (ACR-PILOT-S2)
-- Requisitos: migraciones 001 a 012 aplicadas. PostgreSQL 16+.
--
-- Añade (también un trigger que protege la clasificación de artículos con pedidos pendientes):
--   * orders: borrador persistente (draft), pedido confirmado pendiente de
--     verificación manual de pago (pending_payment) y cancelado (cancelled).
--   * order_items: líneas con instantánea de nombre y precio en centavos.
--   * inventory_movements: libro append-only de reservas y devoluciones de
--     stock con operation_id idempotente.
--
-- products.stock_quantity es el inventario disponible: se descuenta al
-- confirmar el pedido, nunca en el borrador ni para servicios. La
-- verificación del pago no vuelve a descontar. No modifica migraciones ni
-- restricciones previas: solo añade UNIQUE (tenant_id, id) en products para
-- poder referenciarla con FK compuesta (patrón de 005 y 006).
-- =====================================================================

BEGIN;

ALTER TABLE products
    ADD CONSTRAINT uq_products_tenant_id UNIQUE (tenant_id, id);

CREATE TABLE orders (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    order_number BIGINT GENERATED ALWAYS AS IDENTITY,
    channel_id UUID NOT NULL,
    contact_id UUID NOT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'draft',
    currency VARCHAR(10),
    total_cents BIGINT NOT NULL DEFAULT 0,
    awaiting_confirmation BOOLEAN NOT NULL DEFAULT FALSE,
    summarized_total_cents BIGINT,
    confirmed_at TIMESTAMPTZ,
    cancelled_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_orders_tenant_id UNIQUE (tenant_id, id),
    CONSTRAINT uq_orders_tenant_number UNIQUE (tenant_id, order_number),
    CONSTRAINT fk_orders_channel
        FOREIGN KEY (tenant_id, channel_id) REFERENCES channels (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_orders_contact
        FOREIGN KEY (tenant_id, contact_id) REFERENCES contacts (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT ck_orders_status CHECK (status IN ('draft', 'pending_payment', 'cancelled')),
    CONSTRAINT ck_orders_total CHECK (total_cents >= 0),
    CONSTRAINT ck_orders_summarized_total CHECK (summarized_total_cents IS NULL OR summarized_total_cents >= 0),
    CONSTRAINT ck_orders_currency CHECK (currency IS NULL OR currency ~ '^[A-Z]{3}$'),
    CONSTRAINT ck_orders_state CHECK (
        (status = 'draft' AND confirmed_at IS NULL AND cancelled_at IS NULL)
        OR (status = 'pending_payment' AND currency IS NOT NULL AND confirmed_at IS NOT NULL
            AND cancelled_at IS NULL AND NOT awaiting_confirmation)
        OR (status = 'cancelled' AND confirmed_at IS NOT NULL AND cancelled_at IS NOT NULL
            AND NOT awaiting_confirmation)
    )
);

-- Un único borrador abierto por contacto.
CREATE UNIQUE INDEX uq_orders_open_draft ON orders (tenant_id, contact_id) WHERE status = 'draft';
CREATE INDEX idx_orders_contact ON orders (tenant_id, contact_id, created_at DESC);
CREATE INDEX idx_orders_status ON orders (tenant_id, status, created_at DESC);

CREATE TABLE order_items (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    order_id UUID NOT NULL,
    product_id UUID NOT NULL,
    item_type VARCHAR(20) NOT NULL,
    product_name VARCHAR(200) NOT NULL,
    unit_price_cents INTEGER NOT NULL,
    quantity INTEGER NOT NULL,
    line_total_cents BIGINT GENERATED ALWAYS AS (unit_price_cents::BIGINT * quantity) STORED,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_order_items_product UNIQUE (tenant_id, order_id, product_id),
    CONSTRAINT fk_order_items_order
        FOREIGN KEY (tenant_id, order_id) REFERENCES orders (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_order_items_product
        FOREIGN KEY (tenant_id, product_id) REFERENCES products (tenant_id, id) ON DELETE RESTRICT,
    CONSTRAINT ck_order_items_type CHECK (item_type IN ('product', 'service')),
    CONSTRAINT ck_order_items_price CHECK (unit_price_cents >= 0),
    CONSTRAINT ck_order_items_quantity CHECK (quantity BETWEEN 1 AND 1000)
);

CREATE INDEX idx_order_items_order ON order_items (tenant_id, order_id);

-- Libro append-only: cada cambio de products.stock_quantity causado por un pedido deja una fila.
-- operation_id identifica la operación idempotente (el procesamiento del mensaje entrante).
CREATE TABLE inventory_movements (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    product_id UUID NOT NULL,
    order_id UUID NOT NULL,
    operation_id UUID NOT NULL,
    reason VARCHAR(30) NOT NULL,
    quantity_delta INTEGER NOT NULL,
    stock_after INTEGER NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_inventory_movements_operation
        UNIQUE (tenant_id, operation_id, order_id, product_id, reason),
    CONSTRAINT fk_inventory_movements_order
        FOREIGN KEY (tenant_id, order_id) REFERENCES orders (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_inventory_movements_product
        FOREIGN KEY (tenant_id, product_id) REFERENCES products (tenant_id, id) ON DELETE RESTRICT,
    CONSTRAINT ck_inventory_movements_reason
        CHECK (reason IN ('order_confirmed', 'order_modified', 'order_cancelled')),
    CONSTRAINT ck_inventory_movements_delta CHECK (quantity_delta <> 0),
    CONSTRAINT ck_inventory_movements_stock CHECK (stock_after >= 0)
);

-- La devolución por cancelación ocurre una sola vez por pedido y producto.
CREATE UNIQUE INDEX uq_inventory_movements_cancel
    ON inventory_movements (tenant_id, order_id, product_id) WHERE reason = 'order_cancelled';
CREATE INDEX idx_inventory_movements_order ON inventory_movements (tenant_id, order_id);
CREATE INDEX idx_inventory_movements_product ON inventory_movements (tenant_id, product_id, created_at DESC);

ALTER TABLE orders ENABLE ROW LEVEL SECURITY;
ALTER TABLE order_items ENABLE ROW LEVEL SECURITY;
ALTER TABLE inventory_movements ENABLE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_policy ON orders
    USING (tenant_id = NULLIF(current_setting('app.current_tenant', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.current_tenant', true), '')::uuid);
CREATE POLICY tenant_isolation_policy ON order_items
    USING (tenant_id = NULLIF(current_setting('app.current_tenant', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.current_tenant', true), '')::uuid);
CREATE POLICY tenant_isolation_policy ON inventory_movements
    USING (tenant_id = NULLIF(current_setting('app.current_tenant', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.current_tenant', true), '')::uuid);

CREATE TRIGGER trg_orders_updated_at
    BEFORE UPDATE ON orders FOR EACH ROW EXECUTE FUNCTION set_updated_at();
CREATE TRIGGER trg_order_items_updated_at
    BEFORE UPDATE ON order_items FOR EACH ROW EXECUTE FUNCTION set_updated_at();

ALTER TABLE orders OWNER TO akryonix_owner;
ALTER TABLE order_items OWNER TO akryonix_owner;
ALTER TABLE inventory_movements OWNER TO akryonix_owner;

GRANT SELECT, INSERT, UPDATE, DELETE ON orders TO akryonix_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON order_items TO akryonix_app;
-- El libro es append-only para la aplicación: sin UPDATE ni DELETE directos.
GRANT SELECT, INSERT ON inventory_movements TO akryonix_app;

-- La clasificación producto/servicio no cambia mientras el artículo esté en un pedido pendiente de pago
-- (hay unidades reservadas o una promesa vigente). La función corre como propietario para leer pedidos
-- sin depender de app.current_tenant y filtra siempre por el tenant del producto. El UPDATE ya tiene
-- bloqueado el producto, y confirmar/cancelar bloquea el mismo producto, por lo que ambos se serializan.
CREATE FUNCTION products_guard_item_type() RETURNS trigger
    LANGUAGE plpgsql
    SECURITY DEFINER
    SET search_path = public, pg_catalog
AS $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM order_items AS item
        JOIN orders AS o ON o.tenant_id = item.tenant_id AND o.id = item.order_id
        WHERE item.tenant_id = OLD.tenant_id
          AND item.product_id = OLD.id
          AND o.status = 'pending_payment'
    ) THEN
        RAISE EXCEPTION 'No se puede cambiar el tipo de un artículo con pedidos pendientes de pago.'
            USING ERRCODE = '55006';
    END IF;
    RETURN NEW;
END;
$$;

ALTER FUNCTION products_guard_item_type() OWNER TO akryonix_owner;
REVOKE ALL ON FUNCTION products_guard_item_type() FROM PUBLIC;

CREATE TRIGGER trg_products_guard_item_type
    BEFORE UPDATE OF item_type ON products
    FOR EACH ROW
    WHEN (OLD.item_type IS DISTINCT FROM NEW.item_type)
    EXECUTE FUNCTION products_guard_item_type();

COMMIT;
