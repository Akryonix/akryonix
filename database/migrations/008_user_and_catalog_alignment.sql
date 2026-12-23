-- =====================================================================
-- Akryonix - Alineación de usuarios y catálogo de productos/servicios
-- Requisitos: migraciones 001 a 007 aplicadas. PostgreSQL 16+.
-- =====================================================================

BEGIN;

SET ROLE akryonix_owner;

-- Fallar antes de alterar el esquema si existen clasificaciones que no se
-- pueden convertir de manera inequívoca o inventario físico inválido.
DO $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM products
        WHERE attributes ? 'item_type'
          AND (jsonb_typeof(attributes -> 'item_type') <> 'string'
               OR attributes ->> 'item_type' NOT IN ('product', 'service'))
    )
    THEN
        RAISE EXCEPTION 'Existen productos con attributes.item_type no válido.'
            USING ERRCODE = '23514';
    END IF;

    IF EXISTS (SELECT 1 FROM products WHERE stock_quantity < 0) THEN
        RAISE EXCEPTION 'Existen productos con stock negativo.'
            USING ERRCODE = '23514';
    END IF;
END;
$$;

ALTER TABLE users
    ADD COLUMN phone VARCHAR(40),
    ADD COLUMN country VARCHAR(10);

ALTER TABLE products
    ADD COLUMN item_type VARCHAR(20) NOT NULL DEFAULT 'product';

UPDATE products
SET item_type = 'service',
    stock_quantity = 0
WHERE attributes ->> 'item_type' = 'service';

ALTER TABLE products
    ADD CONSTRAINT ck_products_item_type
        CHECK (item_type IN ('product', 'service')),
    ADD CONSTRAINT ck_products_inventory
        CHECK ((item_type = 'product' AND stock_quantity >= 0)
               OR (item_type = 'service' AND stock_quantity = 0));

COMMIT;
