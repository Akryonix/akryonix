-- =====================================================================
-- Akryonix - Idempotencia durable de updates de Telegram
-- Requisitos: migraciones 001 a 003 aplicadas. PostgreSQL 16+.
-- =====================================================================

BEGIN;

SET ROLE akryonix_owner;

ALTER TABLE webhook_events
    ADD COLUMN telegram_update_id BIGINT;

DO $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM webhook_events
        WHERE event_type = 'telegram_update'
          AND (
              jsonb_typeof(payload->'update_id') <> 'number'
              OR payload->>'update_id' !~ '^(0|[1-9][0-9]*)$'
          )
    ) THEN
        RAISE EXCEPTION 'Existen eventos de Telegram con update_id inválido';
    END IF;
END $$;

-- El cast falla y revierte toda la migración si algún entero excede BIGINT.
UPDATE webhook_events
SET telegram_update_id = (payload->>'update_id')::BIGINT
WHERE event_type = 'telegram_update';

ALTER TABLE webhook_events
    ADD CONSTRAINT ck_webhook_events_telegram_update_id_nonnegative
        CHECK (telegram_update_id IS NULL OR telegram_update_id >= 0),
    ADD CONSTRAINT ck_webhook_events_telegram_update_id_required
        CHECK (event_type <> 'telegram_update' OR telegram_update_id IS NOT NULL);

-- La creación falla atómicamente si el histórico contiene IDs conflictivos.
-- El ejecutor administrativo crea el índice porque akryonix_owner no tiene CREATE en public.
RESET ROLE;

CREATE UNIQUE INDEX uq_webhook_events_telegram_update
    ON webhook_events (tenant_id, channel_id, telegram_update_id)
    WHERE telegram_update_id IS NOT NULL;

COMMIT;
