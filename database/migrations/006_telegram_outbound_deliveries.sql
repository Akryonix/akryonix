-- =====================================================================
-- Akryonix - Entrega durable de respuestas salientes por Telegram
-- Requisitos: migraciones 001 a 005 aplicadas. PostgreSQL 16+.
--
-- Registra, por cada mensaje saliente de Telegram, su estado de entrega
-- persistente (pending, sending, sent, failed, uncertain, suppressed),
-- el identificador asignado por Telegram cuando confirma aceptación y la
-- reclamación del job que reservó el intento en curso.
--
-- Garantiza una única fila de entrega por (tenant_id, outbound_message_id),
-- FKs compuestas por tenant y RLS. No modifica restricciones existentes:
-- solo añade UNIQUE (tenant_id, id) en telegram_inbound_processing para
-- poder referenciarla con FK compuesta.
-- =====================================================================

BEGIN;

-- akryonix_owner no tiene CREATE en el esquema public, así que tanto la
-- restricción nueva como la tabla se crean con el ejecutor administrativo
-- y la tabla se transfiere al dueño al final (ver 004 y 005).
ALTER TABLE telegram_inbound_processing
    ADD CONSTRAINT uq_telegram_inbound_processing_tenant_id UNIQUE (tenant_id, id);

CREATE TABLE telegram_outbound_deliveries (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    channel_id UUID NOT NULL,
    contact_id UUID NOT NULL,
    conversation_id UUID NOT NULL,
    outbound_message_id UUID NOT NULL,
    inbound_processing_id UUID NOT NULL,
    telegram_chat_id BIGINT NOT NULL,
    status VARCHAR(25) NOT NULL DEFAULT 'pending',
    attempt_count INTEGER NOT NULL DEFAULT 0,
    provider_message_id BIGINT,
    reason_code VARCHAR(50),
    provider_error_code INTEGER,
    next_attempt_at TIMESTAMPTZ,
    last_job_id UUID,
    last_job_attempt INTEGER,
    last_job_locked_at TIMESTAMPTZ,
    sending_started_at TIMESTAMPTZ,
    completed_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_telegram_outbound_deliveries_message
        UNIQUE (tenant_id, outbound_message_id),
    CONSTRAINT fk_telegram_outbound_deliveries_channel
        FOREIGN KEY (tenant_id, channel_id) REFERENCES channels (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_telegram_outbound_deliveries_contact
        FOREIGN KEY (tenant_id, contact_id) REFERENCES contacts (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_telegram_outbound_deliveries_conversation
        FOREIGN KEY (tenant_id, conversation_id) REFERENCES conversations (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_telegram_outbound_deliveries_outbound
        FOREIGN KEY (tenant_id, outbound_message_id) REFERENCES messages (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_telegram_outbound_deliveries_inbound_processing
        FOREIGN KEY (tenant_id, inbound_processing_id)
        REFERENCES telegram_inbound_processing (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT ck_telegram_outbound_deliveries_status
        CHECK (status IN ('pending', 'sending', 'sent', 'failed', 'uncertain', 'suppressed')),
    CONSTRAINT ck_telegram_outbound_deliveries_attempt_count
        CHECK (attempt_count >= 0),
    CONSTRAINT ck_telegram_outbound_deliveries_provider_message_id
        CHECK (provider_message_id IS NULL OR provider_message_id >= 0),
    CONSTRAINT ck_telegram_outbound_deliveries_job_attempt
        CHECK (last_job_attempt IS NULL OR last_job_attempt >= 1),
    CONSTRAINT ck_telegram_outbound_deliveries_state
        CHECK (
            (status = 'pending'
                AND provider_message_id IS NULL AND completed_at IS NULL AND sending_started_at IS NULL)
            OR
            (status = 'sending'
                AND provider_message_id IS NULL AND completed_at IS NULL AND sending_started_at IS NOT NULL
                AND last_job_id IS NOT NULL AND last_job_attempt IS NOT NULL AND last_job_locked_at IS NOT NULL)
            OR
            (status = 'sent'
                AND provider_message_id IS NOT NULL AND completed_at IS NOT NULL AND next_attempt_at IS NULL)
            OR
            (status = 'failed'
                AND provider_message_id IS NULL AND completed_at IS NOT NULL
                AND reason_code IS NOT NULL AND next_attempt_at IS NULL)
            OR
            (status = 'uncertain'
                AND completed_at IS NOT NULL AND reason_code IS NOT NULL AND next_attempt_at IS NULL)
            OR
            (status = 'suppressed'
                AND provider_message_id IS NULL AND completed_at IS NOT NULL
                AND reason_code IS NOT NULL AND next_attempt_at IS NULL)
        )
);

CREATE INDEX idx_telegram_outbound_deliveries_conversation
    ON telegram_outbound_deliveries (tenant_id, conversation_id);

CREATE INDEX idx_telegram_outbound_deliveries_status
    ON telegram_outbound_deliveries (tenant_id, status);

ALTER TABLE telegram_outbound_deliveries ENABLE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_policy ON telegram_outbound_deliveries
    USING (tenant_id = NULLIF(current_setting('app.current_tenant', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.current_tenant', true), '')::uuid);

CREATE TRIGGER trg_telegram_outbound_deliveries_updated_at
    BEFORE UPDATE ON telegram_outbound_deliveries
    FOR EACH ROW EXECUTE FUNCTION set_updated_at();

ALTER TABLE telegram_outbound_deliveries OWNER TO akryonix_owner;
GRANT SELECT, INSERT, UPDATE, DELETE ON telegram_outbound_deliveries TO akryonix_app;

COMMIT;
