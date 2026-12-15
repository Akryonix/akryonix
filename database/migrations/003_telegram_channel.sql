-- =====================================================================
-- Akryonix - Canal de Telegram para el sandbox (003_telegram_channel.sql)
-- Requisitos: migraciones 001 y 002 aplicadas. PostgreSQL 16+.
-- =====================================================================

BEGIN;

SET ROLE akryonix_owner;

ALTER TABLE channels
    DROP CONSTRAINT ck_channels_type,
    ADD CONSTRAINT ck_channels_type
        CHECK (channel_type IN ('whatsapp', 'instagram', 'messenger', 'telegram'));

RESET ROLE;

COMMIT;
