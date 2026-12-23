-- =====================================================================
-- Akryonix - Procesamiento durable de mensajes entrantes de Telegram
-- Requisitos: migraciones 001 a 004 aplicadas. PostgreSQL 16+.
--
-- Registra, por cada mensaje de Telegram, qué evento lo originó, el mensaje
-- entrante guardado y el resultado del procesamiento. Es la clave de
-- idempotencia (tenant, canal, chat, mensaje) y permite retomar un job
-- recuperado sin duplicar el mensaje ni su respuesta.
--
-- No modifica restricciones existentes de messages ni de webhook_events:
-- solo añade UNIQUE (tenant_id, id) para poder referenciarlas con FK compuesta.
-- El id externo de mensajes de Telegram se guarda con el prefijo
-- 'tg:<channel_id>:<chat_id>:<message_id>', así el índice único por tenant
-- de messages no puede colisionar entre canales ni con ids de WhatsApp.
-- =====================================================================

BEGIN;

-- akryonix_owner no tiene CREATE en el esquema public, así que ni los índices
-- únicos ni la tabla nueva pueden crearse con ese rol (ver 004). Todo lo crea
-- el ejecutor administrativo y la tabla nueva se transfiere al dueño al final.
ALTER TABLE messages
    ADD CONSTRAINT uq_messages_tenant_id UNIQUE (tenant_id, id);

ALTER TABLE webhook_events
    ADD CONSTRAINT uq_webhook_events_tenant_id UNIQUE (tenant_id, id);

CREATE TABLE telegram_inbound_processing (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    channel_id UUID NOT NULL,
    webhook_event_id UUID NOT NULL,
    telegram_chat_id BIGINT NOT NULL,
    telegram_message_id BIGINT NOT NULL,
    contact_id UUID NOT NULL,
    conversation_id UUID NOT NULL,
    inbound_message_id UUID NOT NULL,
    status VARCHAR(25) NOT NULL DEFAULT 'inbound_persisted',
    outcome VARCHAR(30),
    outbound_message_id UUID,
    completed_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_telegram_inbound_processing_message
        UNIQUE (tenant_id, channel_id, telegram_chat_id, telegram_message_id),
    CONSTRAINT uq_telegram_inbound_processing_event
        UNIQUE (tenant_id, webhook_event_id),
    CONSTRAINT fk_telegram_inbound_processing_channel
        FOREIGN KEY (tenant_id, channel_id) REFERENCES channels (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_telegram_inbound_processing_event
        FOREIGN KEY (tenant_id, webhook_event_id) REFERENCES webhook_events (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_telegram_inbound_processing_contact
        FOREIGN KEY (tenant_id, contact_id) REFERENCES contacts (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_telegram_inbound_processing_conversation
        FOREIGN KEY (tenant_id, conversation_id) REFERENCES conversations (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_telegram_inbound_processing_inbound
        FOREIGN KEY (tenant_id, inbound_message_id) REFERENCES messages (tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_telegram_inbound_processing_outbound
        FOREIGN KEY (tenant_id, outbound_message_id) REFERENCES messages (tenant_id, id),
    CONSTRAINT ck_telegram_inbound_processing_status
        CHECK (status IN ('inbound_persisted', 'completed')),
    CONSTRAINT ck_telegram_inbound_processing_outcome
        CHECK (outcome IS NULL OR outcome IN (
            'reply_queued', 'no_active_bot', 'human_attending', 'conversation_closed')),
    CONSTRAINT ck_telegram_inbound_processing_message_id
        CHECK (telegram_message_id >= 0),
    CONSTRAINT ck_telegram_inbound_processing_completion
        CHECK (
            (status = 'inbound_persisted'
                AND outcome IS NULL AND completed_at IS NULL AND outbound_message_id IS NULL)
            OR
            (status = 'completed'
                AND outcome IS NOT NULL AND completed_at IS NOT NULL
                AND (outcome = 'reply_queued') = (outbound_message_id IS NOT NULL))
        )
);

CREATE INDEX idx_telegram_inbound_processing_conversation
    ON telegram_inbound_processing (tenant_id, conversation_id);

ALTER TABLE telegram_inbound_processing ENABLE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation_policy ON telegram_inbound_processing
    USING (tenant_id = NULLIF(current_setting('app.current_tenant', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.current_tenant', true), '')::uuid);

CREATE TRIGGER trg_telegram_inbound_processing_updated_at
    BEFORE UPDATE ON telegram_inbound_processing
    FOR EACH ROW EXECUTE FUNCTION set_updated_at();

ALTER TABLE telegram_inbound_processing OWNER TO akryonix_owner;
GRANT SELECT, INSERT, UPDATE, DELETE ON telegram_inbound_processing TO akryonix_app;

COMMIT;
