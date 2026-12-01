-- =====================================================================
-- Akryonix - Fase bot (002_bot_phase.sql)
-- Requisitos: 001_initial_schema.sql aplicado. PostgreSQL 16+.
--
-- Contenido:
--   1. Roles separados: akryonix_owner (dueño) y akryonix_app (aplicación)
--   2. Correcciones a tablas existentes (email, estados, columnas nuevas)
--   3. Tablas nuevas: conocimiento, canales y autenticación
--   4. FKs compuestas (tenant_id, id) para impedir mezclar tenants
--   5. CHECK en campos de estado y tipo
--   6. Un solo bot activo por canal y un bot por defecto por tenant
--   7. RLS y triggers updated_at en las tablas nuevas
--   8. Cola de jobs: reintentos acotados y liberación de jobs trabados
--   9. Funciones SECURITY DEFINER nuevas para operaciones pre-tenant
--  10. pgvector: hnsw.iterative_scan
--  11. Ownership, permisos y REVOKE EXECUTE FROM PUBLIC
--
-- Se ejecuta en una sola transacción: si algo falla no se aplica nada.
-- =====================================================================

BEGIN;

-- =====================================================================
-- 1. ROLES
-- =====================================================================
-- akryonix_owner: dueño de tablas y funciones; corre las migraciones.
--                 Como dueño se salta el RLS: la app NUNCA debe usarlo.
-- akryonix_app:   rol de la aplicación; sin ownership ni BYPASSRLS.
-- Ambos son NOLOGIN. Los usuarios con login se crean fuera de las
-- migraciones (ver database/README.md).

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'akryonix_owner') THEN
        CREATE ROLE akryonix_owner NOLOGIN;
    END IF;

    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'akryonix_app') THEN
        CREATE ROLE akryonix_app NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;
    END IF;

    -- Quien corre la migración necesita ser miembro del dueño para
    -- transferirle los objetos (paso 11).
    EXECUTE format('GRANT akryonix_owner TO %I', current_user);
END $$;

-- Utilidad temporal: borra la FK de una sola columna, sin depender del
-- nombre que PostgreSQL le asignó en 001.
CREATE FUNCTION pg_temp.drop_single_column_fk(p_table REGCLASS, p_column TEXT)
RETURNS VOID
LANGUAGE plpgsql
AS $$
DECLARE
    fk RECORD;
BEGIN
    FOR fk IN
        SELECT con.conname
        FROM pg_constraint con
        JOIN pg_attribute att
          ON att.attrelid = con.conrelid
         AND att.attnum = con.conkey[1]
        WHERE con.contype = 'f'
          AND con.conrelid = p_table
          AND array_length(con.conkey, 1) = 1
          AND att.attname = p_column
    LOOP
        EXECUTE format('ALTER TABLE %s DROP CONSTRAINT %I', p_table, fk.conname);
    END LOOP;
END;
$$;

-- =====================================================================
-- 2. CORRECCIONES A TABLAS EXISTENTES
-- =====================================================================

-- 2.1 tenants: el estado de prueba vive solo en subscriptions.status
UPDATE tenants SET status = 'active' WHERE status = 'trial';

-- 2.2 users: email único sin importar mayúsculas (también acelera el login,
--     que ya busca por LOWER(email))
ALTER TABLE users DROP CONSTRAINT IF EXISTS users_email_key;
CREATE UNIQUE INDEX uq_users_email_lower ON users (LOWER(email));

-- 2.3 channels: Embedded Signup de Meta y estado de conexión
ALTER TABLE channels
    ADD COLUMN waba_id VARCHAR(100),
    ADD COLUMN token_expires_at TIMESTAMPTZ,
    ADD COLUMN connection_status VARCHAR(30) NOT NULL DEFAULT 'connected';

-- 2.4 bot_configs: qué puede hacer el bot (reemplaza la idea de "tipos de bot")
ALTER TABLE bot_configs
    ADD COLUMN enabled_tools JSONB NOT NULL
        DEFAULT '{"catalog": true, "leads": true, "faq": true, "handoff": true}'::jsonb;

-- 2.5 conversations: qué bot atendió y conversaciones de prueba
ALTER TABLE conversations
    ADD COLUMN bot_config_id UUID,
    ADD COLUMN is_test BOOLEAN NOT NULL DEFAULT FALSE;

CREATE INDEX idx_conversations_tenant_bot ON conversations (tenant_id, bot_config_id);

-- 2.6 messages: el payload crudo pasa a webhook_events
ALTER TABLE messages DROP COLUMN IF EXISTS raw_payload;

-- =====================================================================
-- 3. TABLAS NUEVAS
-- =====================================================================
-- Todas llevan tenant_id, índice encabezado por tenant_id, RLS y
-- (salvo audit_logs, que es inmutable) trigger updated_at.

-- 3.1 Archivos subidos a la base de conocimiento (PDFs, catálogos)
CREATE TABLE knowledge_documents (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    file_name VARCHAR(255) NOT NULL,
    file_url TEXT NOT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'pending',
    chunk_count INTEGER NOT NULL DEFAULT 0,
    error_message TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_knowledge_documents_tenant_id UNIQUE (tenant_id, id),
    CONSTRAINT ck_knowledge_documents_status
        CHECK (status IN ('pending', 'processing', 'ready', 'error')),
    CONSTRAINT ck_knowledge_documents_chunk_count CHECK (chunk_count >= 0)
);

CREATE INDEX idx_knowledge_documents_tenant_status
    ON knowledge_documents (tenant_id, status);

-- Fragmentos que salen de un mismo documento
ALTER TABLE knowledge_items ADD COLUMN document_id UUID;
CREATE INDEX idx_knowledge_items_tenant_document
    ON knowledge_items (tenant_id, document_id);

-- 3.2 Plantillas de WhatsApp (para escribir fuera de la ventana de 24 h)
CREATE TABLE message_templates (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    channel_id UUID NOT NULL,
    name VARCHAR(120) NOT NULL,
    language VARCHAR(10) NOT NULL DEFAULT 'es',
    category VARCHAR(30) NOT NULL DEFAULT 'utility',
    body TEXT NOT NULL,
    variables JSONB NOT NULL DEFAULT '[]'::jsonb,
    meta_status VARCHAR(30) NOT NULL DEFAULT 'draft',
    external_template_id VARCHAR(100),           -- ID asignado por Meta
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_message_templates_channel_name_lang
        UNIQUE (tenant_id, channel_id, name, language),
    CONSTRAINT ck_message_templates_category
        CHECK (category IN ('marketing', 'utility', 'authentication')),
    CONSTRAINT ck_message_templates_meta_status
        CHECK (meta_status IN ('draft', 'pending', 'approved', 'rejected', 'paused', 'disabled'))
);

-- 3.3 Webhooks recibidos: se guardan apenas llegan y se procesan por la cola.
--     payload_hash (SHA-256 del cuerpo, calculado en el backend) descarta
--     los reintentos de Meta antes de encolar.
CREATE TABLE webhook_events (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    channel_id UUID NOT NULL,
    event_type VARCHAR(60) NOT NULL,              -- campo de Meta: 'messages', 'statuses', ...
    payload JSONB NOT NULL,
    payload_hash VARCHAR(64) NOT NULL,
    status VARCHAR(25) NOT NULL DEFAULT 'pending',
    attempts INTEGER NOT NULL DEFAULT 0,
    last_error TEXT,
    processed_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_webhook_events_dedupe UNIQUE (tenant_id, channel_id, payload_hash),
    CONSTRAINT ck_webhook_events_status
        CHECK (status IN ('pending', 'processing', 'processed', 'failed', 'ignored')),
    CONSTRAINT ck_webhook_events_attempts CHECK (attempts >= 0)
);

CREATE INDEX idx_webhook_events_tenant_status_created
    ON webhook_events (tenant_id, status, created_at);

-- 3.4 Sesiones del dashboard (refresh tokens)
CREATE TABLE user_sessions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    user_id UUID NOT NULL,
    refresh_token_hash TEXT NOT NULL UNIQUE,
    expires_at TIMESTAMPTZ NOT NULL,
    revoked_at TIMESTAMPTZ,
    user_agent TEXT,
    ip_address INET,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_user_sessions_tenant_user ON user_sessions (tenant_id, user_id);

-- 3.5 Tokens de verificación de email y recuperación de contraseña
CREATE TABLE auth_tokens (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    user_id UUID NOT NULL,
    type VARCHAR(30) NOT NULL,
    token_hash TEXT NOT NULL UNIQUE,
    expires_at TIMESTAMPTZ NOT NULL,
    used_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT ck_auth_tokens_type CHECK (type IN ('verify_email', 'reset_password'))
);

CREATE INDEX idx_auth_tokens_tenant_user_type ON auth_tokens (tenant_id, user_id, type);

-- 3.6 Invitaciones al equipo (el backend valida saas_plans.max_users)
CREATE TABLE invitations (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    email VARCHAR(255) NOT NULL,
    role VARCHAR(40) NOT NULL DEFAULT 'user',
    token_hash TEXT NOT NULL UNIQUE,
    invited_by UUID,
    expires_at TIMESTAMPTZ NOT NULL,
    accepted_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT ck_invitations_role CHECK (role IN ('admin', 'user'))
);

CREATE UNIQUE INDEX uq_invitations_pending_email
    ON invitations (tenant_id, LOWER(email))
    WHERE accepted_at IS NULL;

-- 3.7 Auditoría: quién cambió el prompt, conectó un canal o borró información.
--     Inmutable: la app solo puede insertar y leer (ver paso 11).
CREATE TABLE audit_logs (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    user_id UUID,
    action VARCHAR(60) NOT NULL,                  -- ej. 'bot_config.updated', 'channel.connected'
    entity_type VARCHAR(60) NOT NULL,
    entity_id UUID,
    changes JSONB NOT NULL DEFAULT '{}'::jsonb,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_audit_logs_tenant_created ON audit_logs (tenant_id, created_at DESC);
CREATE INDEX idx_audit_logs_tenant_entity ON audit_logs (tenant_id, entity_type, entity_id);

-- =====================================================================
-- 4. FKs COMPUESTAS (tenant_id, id)
-- =====================================================================
-- Una fila hija solo puede apuntar a un padre del MISMO tenant.
-- Las columnas nullable usan ON DELETE SET NULL (columna) para no
-- anular tenant_id (sintaxis de PostgreSQL 15+).

ALTER TABLE users         ADD CONSTRAINT uq_users_tenant_id         UNIQUE (tenant_id, id);
ALTER TABLE channels      ADD CONSTRAINT uq_channels_tenant_id      UNIQUE (tenant_id, id);
ALTER TABLE bot_configs   ADD CONSTRAINT uq_bot_configs_tenant_id   UNIQUE (tenant_id, id);
ALTER TABLE contacts      ADD CONSTRAINT uq_contacts_tenant_id      UNIQUE (tenant_id, id);
ALTER TABLE conversations ADD CONSTRAINT uq_conversations_tenant_id UNIQUE (tenant_id, id);

-- Quitar las FKs simples de 001 que se reemplazan
DO $$
BEGIN
    PERFORM pg_temp.drop_single_column_fk('user_identities', 'user_id');
    PERFORM pg_temp.drop_single_column_fk('bot_configs',     'channel_id');
    PERFORM pg_temp.drop_single_column_fk('contacts',        'channel_id');
    PERFORM pg_temp.drop_single_column_fk('conversations',   'channel_id');
    PERFORM pg_temp.drop_single_column_fk('conversations',   'contact_id');
    PERFORM pg_temp.drop_single_column_fk('conversations',   'assigned_user_id');
    PERFORM pg_temp.drop_single_column_fk('messages',        'conversation_id');
    PERFORM pg_temp.drop_single_column_fk('leads',           'contact_id');
    PERFORM pg_temp.drop_single_column_fk('leads',           'conversation_id');
    PERFORM pg_temp.drop_single_column_fk('leads',           'assigned_user_id');
END $$;

-- Tablas existentes
ALTER TABLE user_identities
    ADD CONSTRAINT fk_user_identities_user
        FOREIGN KEY (tenant_id, user_id) REFERENCES users (tenant_id, id) ON DELETE CASCADE;

ALTER TABLE bot_configs
    ADD CONSTRAINT fk_bot_configs_channel
        FOREIGN KEY (tenant_id, channel_id) REFERENCES channels (tenant_id, id) ON DELETE CASCADE;

ALTER TABLE contacts
    ADD CONSTRAINT fk_contacts_channel
        FOREIGN KEY (tenant_id, channel_id) REFERENCES channels (tenant_id, id) ON DELETE CASCADE;

ALTER TABLE conversations
    ADD CONSTRAINT fk_conversations_channel
        FOREIGN KEY (tenant_id, channel_id) REFERENCES channels (tenant_id, id) ON DELETE CASCADE,
    ADD CONSTRAINT fk_conversations_contact
        FOREIGN KEY (tenant_id, contact_id) REFERENCES contacts (tenant_id, id) ON DELETE CASCADE,
    ADD CONSTRAINT fk_conversations_assigned_user
        FOREIGN KEY (tenant_id, assigned_user_id) REFERENCES users (tenant_id, id)
        ON DELETE SET NULL (assigned_user_id),
    ADD CONSTRAINT fk_conversations_bot_config
        FOREIGN KEY (tenant_id, bot_config_id) REFERENCES bot_configs (tenant_id, id)
        ON DELETE SET NULL (bot_config_id);

ALTER TABLE messages
    ADD CONSTRAINT fk_messages_conversation
        FOREIGN KEY (tenant_id, conversation_id) REFERENCES conversations (tenant_id, id) ON DELETE CASCADE;

ALTER TABLE leads
    ADD CONSTRAINT fk_leads_contact
        FOREIGN KEY (tenant_id, contact_id) REFERENCES contacts (tenant_id, id) ON DELETE CASCADE,
    ADD CONSTRAINT fk_leads_conversation
        FOREIGN KEY (tenant_id, conversation_id) REFERENCES conversations (tenant_id, id)
        ON DELETE SET NULL (conversation_id),
    ADD CONSTRAINT fk_leads_assigned_user
        FOREIGN KEY (tenant_id, assigned_user_id) REFERENCES users (tenant_id, id)
        ON DELETE SET NULL (assigned_user_id);

ALTER TABLE knowledge_items
    ADD CONSTRAINT fk_knowledge_items_document
        FOREIGN KEY (tenant_id, document_id) REFERENCES knowledge_documents (tenant_id, id) ON DELETE CASCADE;

-- Tablas nuevas
ALTER TABLE message_templates
    ADD CONSTRAINT fk_message_templates_channel
        FOREIGN KEY (tenant_id, channel_id) REFERENCES channels (tenant_id, id) ON DELETE CASCADE;

ALTER TABLE webhook_events
    ADD CONSTRAINT fk_webhook_events_channel
        FOREIGN KEY (tenant_id, channel_id) REFERENCES channels (tenant_id, id) ON DELETE CASCADE;

ALTER TABLE user_sessions
    ADD CONSTRAINT fk_user_sessions_user
        FOREIGN KEY (tenant_id, user_id) REFERENCES users (tenant_id, id) ON DELETE CASCADE;

ALTER TABLE auth_tokens
    ADD CONSTRAINT fk_auth_tokens_user
        FOREIGN KEY (tenant_id, user_id) REFERENCES users (tenant_id, id) ON DELETE CASCADE;

ALTER TABLE invitations
    ADD CONSTRAINT fk_invitations_invited_by
        FOREIGN KEY (tenant_id, invited_by) REFERENCES users (tenant_id, id)
        ON DELETE SET NULL (invited_by);

ALTER TABLE audit_logs
    ADD CONSTRAINT fk_audit_logs_user
        FOREIGN KEY (tenant_id, user_id) REFERENCES users (tenant_id, id)
        ON DELETE SET NULL (user_id);

-- product_code solo acepta productos de Akryonix (saas_products.code)
ALTER TABLE jobs
    ADD CONSTRAINT fk_jobs_product_code
        FOREIGN KEY (product_code) REFERENCES saas_products (code) ON UPDATE CASCADE;

ALTER TABLE usage_daily
    ADD CONSTRAINT fk_usage_daily_product_code
        FOREIGN KEY (product_code) REFERENCES saas_products (code) ON UPDATE CASCADE;

-- =====================================================================
-- 5. CHECK EN CAMPOS DE ESTADO Y TIPO
-- =====================================================================

ALTER TABLE tenants
    ADD CONSTRAINT ck_tenants_status CHECK (status IN ('active', 'suspended'));

ALTER TABLE subscriptions
    ADD CONSTRAINT ck_subscriptions_status
        CHECK (status IN ('trialing', 'active', 'past_due', 'canceled'));

ALTER TABLE users
    ADD CONSTRAINT ck_users_role CHECK (role IN ('owner', 'admin', 'user'));

ALTER TABLE user_identities
    ADD CONSTRAINT ck_user_identities_provider CHECK (provider IN ('google', 'facebook'));

ALTER TABLE channels
    ADD CONSTRAINT ck_channels_type
        CHECK (channel_type IN ('whatsapp', 'instagram', 'messenger')),
    ADD CONSTRAINT ck_channels_connection_status
        CHECK (connection_status IN ('connected', 'token_expired', 'error'));

ALTER TABLE knowledge_items
    ADD CONSTRAINT ck_knowledge_items_category CHECK (category IN ('faq', 'policy', 'doc'));

ALTER TABLE conversations
    ADD CONSTRAINT ck_conversations_status CHECK (status IN ('bot', 'human', 'closed'));

ALTER TABLE messages
    ADD CONSTRAINT ck_messages_direction CHECK (direction IN ('inbound', 'outbound')),
    ADD CONSTRAINT ck_messages_sender_type
        CHECK (sender_type IN ('contact', 'bot', 'human', 'system')),
    ADD CONSTRAINT ck_messages_message_type
        CHECK (message_type IN (
            'text', 'image', 'audio', 'video', 'document', 'sticker', 'location',
            'contacts', 'interactive', 'button', 'reaction', 'template', 'unsupported'
        )),
    ADD CONSTRAINT ck_messages_status
        CHECK (status IN ('received', 'queued', 'sent', 'delivered', 'read', 'failed'));

ALTER TABLE leads
    ADD CONSTRAINT ck_leads_source CHECK (source IN ('whatsapp_bot', 'web_service', 'manual')),
    ADD CONSTRAINT ck_leads_stage CHECK (stage IN ('new', 'qualified', 'proposal', 'won', 'lost'));

ALTER TABLE jobs
    ADD CONSTRAINT ck_jobs_status
        CHECK (status IN ('pending', 'processing', 'completed', 'failed')),
    ADD CONSTRAINT ck_jobs_job_type
        CHECK (job_type IN (
            'process_webhook_event', 'process_inbound_message',
            'send_outbound_message', 'process_knowledge_document'
        )),
    ADD CONSTRAINT ck_jobs_attempts
        CHECK (attempts >= 0 AND max_attempts >= 1 AND attempts <= max_attempts);

-- =====================================================================
-- 6. BOT_CONFIGS: UN BOT ACTIVO POR CANAL + BOT POR DEFECTO
-- =====================================================================
-- El worker busca el bot activo del canal del mensaje; si no hay, usa el
-- bot por defecto del tenant (channel_id IS NULL). El contenido de los
-- JSONB se valida en el backend; aquí solo se exige que sean objetos.

CREATE UNIQUE INDEX uq_bot_configs_channel_active
    ON bot_configs (tenant_id, channel_id)
    WHERE is_active AND channel_id IS NOT NULL;

CREATE UNIQUE INDEX uq_bot_configs_tenant_default
    ON bot_configs (tenant_id)
    WHERE is_active AND channel_id IS NULL;

ALTER TABLE bot_configs
    ADD CONSTRAINT ck_bot_configs_json_objects CHECK (
        jsonb_typeof(handoff_rules)  = 'object' AND
        jsonb_typeof(business_hours) = 'object' AND
        jsonb_typeof(enabled_tools)  = 'object'
    );

-- =====================================================================
-- 7. RLS Y TRIGGERS updated_at EN TABLAS NUEVAS
-- =====================================================================

DO $$
DECLARE
    tbl TEXT;
BEGIN
    FOREACH tbl IN ARRAY ARRAY[
        'knowledge_documents', 'message_templates', 'webhook_events',
        'user_sessions', 'auth_tokens', 'invitations', 'audit_logs'
    ] LOOP
        EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY', tbl);
        EXECUTE format(
            'CREATE POLICY tenant_isolation_policy ON %I
             USING (tenant_id = NULLIF(current_setting(''app.current_tenant'', true), '''')::uuid)
             WITH CHECK (tenant_id = NULLIF(current_setting(''app.current_tenant'', true), '''')::uuid);',
            tbl
        );
    END LOOP;

    FOREACH tbl IN ARRAY ARRAY[
        'knowledge_documents', 'message_templates', 'webhook_events',
        'user_sessions', 'auth_tokens', 'invitations'
    ] LOOP
        EXECUTE format(
            'CREATE TRIGGER trg_%I_updated_at
             BEFORE UPDATE ON %I
             FOR EACH ROW
             EXECUTE FUNCTION set_updated_at();',
            tbl, tbl
        );
    END LOOP;
END $$;

-- =====================================================================
-- 8. COLA DE JOBS
-- =====================================================================

-- 8.1 claim_next_job: ya no toma jobs que agotaron sus intentos
CREATE OR REPLACE FUNCTION claim_next_job(p_product_code TEXT DEFAULT NULL)
RETURNS SETOF jobs
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $$
DECLARE
    claimed_job jobs%ROWTYPE;
BEGIN
    SELECT j.*
    INTO claimed_job
    FROM jobs j
    WHERE j.status = 'pending'
      AND j.available_at <= NOW()
      AND j.attempts < j.max_attempts
      AND (p_product_code IS NULL OR j.product_code = p_product_code)
    ORDER BY j.available_at ASC, j.created_at ASC
    FOR UPDATE SKIP LOCKED
    LIMIT 1;

    IF claimed_job.id IS NULL THEN
        RETURN;
    END IF;

    UPDATE jobs
    SET status = 'processing',
        locked_at = NOW(),
        attempts = attempts + 1
    WHERE id = claimed_job.id
    RETURNING * INTO claimed_job;

    RETURN NEXT claimed_job;
END;
$$;

-- 8.2 release_stale_jobs: libera jobs trabados en 'processing' (worker caído).
--     Si les quedan intentos vuelven a 'pending' con espera exponencial
--     (30 s, 60 s, 120 s, ...); si no, pasan a 'failed'.
--     El worker la llama periódicamente. Devuelve cuántos jobs liberó.
CREATE OR REPLACE FUNCTION release_stale_jobs(p_timeout INTERVAL DEFAULT INTERVAL '5 minutes')
RETURNS INTEGER
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $$
DECLARE
    released INTEGER;
BEGIN
    UPDATE jobs
    SET status = CASE WHEN attempts >= max_attempts THEN 'failed' ELSE 'pending' END,
        available_at = CASE
            WHEN attempts >= max_attempts THEN available_at
            ELSE NOW() + make_interval(secs => 30 * power(2, GREATEST(attempts - 1, 0)))
        END,
        locked_at = NULL,
        last_error = 'Liberado por release_stale_jobs: sin respuesta del worker tras ' || p_timeout::TEXT
    WHERE status = 'processing'
      AND locked_at < NOW() - p_timeout;

    GET DIAGNOSTICS released = ROW_COUNT;
    RETURN released;
END;
$$;

-- =====================================================================
-- 9. FUNCIONES SECURITY DEFINER PARA OPERACIONES PRE-TENANT (NUEVAS)
-- =====================================================================
-- Estas peticiones llegan solo con un token (sin tenant conocido), así que
-- el RLS bloquearía la búsqueda. Devuelven solo registros vigentes; luego
-- el backend fija app.current_tenant y actualiza la fila bajo RLS.

-- 9.1 Refrescar sesión del dashboard
CREATE OR REPLACE FUNCTION auth_find_session(p_refresh_token_hash TEXT)
RETURNS TABLE (
    session_id UUID,
    tenant_id UUID,
    user_id UUID,
    expires_at TIMESTAMPTZ
)
LANGUAGE sql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $$
    SELECT s.id, s.tenant_id, s.user_id, s.expires_at
    FROM user_sessions s
    WHERE s.refresh_token_hash = p_refresh_token_hash
      AND s.revoked_at IS NULL
      AND s.expires_at > NOW()
    LIMIT 1;
$$;

-- 9.2 Verificar email / recuperar contraseña desde el enlace del correo
CREATE OR REPLACE FUNCTION auth_find_token(p_token_hash TEXT, p_type TEXT)
RETURNS TABLE (
    token_id UUID,
    tenant_id UUID,
    user_id UUID,
    expires_at TIMESTAMPTZ
)
LANGUAGE sql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $$
    SELECT t.id, t.tenant_id, t.user_id, t.expires_at
    FROM auth_tokens t
    WHERE t.token_hash = p_token_hash
      AND t.type = p_type
      AND t.used_at IS NULL
      AND t.expires_at > NOW()
    LIMIT 1;
$$;

-- 9.3 Aceptar una invitación desde el enlace del correo
CREATE OR REPLACE FUNCTION auth_find_invitation(p_token_hash TEXT)
RETURNS TABLE (
    invitation_id UUID,
    tenant_id UUID,
    email VARCHAR(255),
    role VARCHAR(40),
    expires_at TIMESTAMPTZ
)
LANGUAGE sql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $$
    SELECT i.id, i.tenant_id, i.email, i.role, i.expires_at
    FROM invitations i
    WHERE i.token_hash = p_token_hash
      AND i.accepted_at IS NULL
      AND i.expires_at > NOW()
    LIMIT 1;
$$;

-- =====================================================================
-- 10. PGVECTOR: hnsw.iterative_scan
-- =====================================================================
-- El filtro de RLS se aplica después del escaneo HNSW. Sin iterative_scan,
-- un tenant pequeño puede recibir 0 resultados porque los vecinos más
-- cercanos eran de otros tenants. Requiere pgvector 0.8+.

DO $$
DECLARE
    vector_version TEXT;
BEGIN
    SELECT extversion INTO vector_version FROM pg_extension WHERE extname = 'vector';

    IF vector_version IS NULL THEN
        RAISE WARNING 'pgvector no está instalado: hnsw.iterative_scan no se configuró.';
    ELSIF string_to_array(split_part(vector_version, '-', 1), '.')::INT[] < ARRAY[0, 8] THEN
        RAISE WARNING 'pgvector % es menor a 0.8: actualizar la extensión y configurar hnsw.iterative_scan = relaxed_order.', vector_version;
    ELSE
        EXECUTE format('ALTER DATABASE %I SET hnsw.iterative_scan = %L',
                       current_database(), 'relaxed_order');
    END IF;
EXCEPTION
    WHEN insufficient_privilege THEN
        RAISE WARNING 'Sin permiso para ALTER DATABASE: configurar hnsw.iterative_scan = relaxed_order en la sesión desde el backend.';
END $$;

-- =====================================================================
-- 11. OWNERSHIP, PERMISOS Y REVOKE EXECUTE
-- =====================================================================

-- 11.1 akryonix_owner pasa a ser dueño de todas las tablas y funciones
--      propias del esquema (se excluyen las de extensiones como pgcrypto).
DO $$
DECLARE
    obj RECORD;
BEGIN
    FOR obj IN
        SELECT c.oid::regclass AS name
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = 'public'
          AND c.relkind IN ('r', 'p', 'v', 'm', 'S')
          AND c.relowner <> 'akryonix_owner'::regrole
          AND NOT EXISTS (
              SELECT 1 FROM pg_depend d
              WHERE d.classid = 'pg_class'::regclass AND d.objid = c.oid AND d.deptype = 'e'
          )
    LOOP
        EXECUTE format('ALTER TABLE %s OWNER TO akryonix_owner', obj.name);
    END LOOP;

    FOR obj IN
        SELECT p.oid::regprocedure AS name
        FROM pg_proc p
        JOIN pg_namespace n ON n.oid = p.pronamespace
        WHERE n.nspname = 'public'
          AND p.proowner <> 'akryonix_owner'::regrole
          AND NOT EXISTS (
              SELECT 1 FROM pg_depend d
              WHERE d.classid = 'pg_proc'::regclass AND d.objid = p.oid AND d.deptype = 'e'
          )
    LOOP
        EXECUTE format('ALTER FUNCTION %s OWNER TO akryonix_owner', obj.name);
    END LOOP;
END $$;

-- 11.2 Permisos de la aplicación
GRANT USAGE ON SCHEMA public TO akryonix_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO akryonix_app;

-- Catálogo SaaS: solo lectura para la app (se edita por migración/seed)
REVOKE INSERT, UPDATE, DELETE ON saas_products, saas_plans, saas_plan_products FROM akryonix_app;

-- Auditoría inmutable
REVOKE UPDATE, DELETE ON audit_logs FROM akryonix_app;

-- Tablas futuras creadas por akryonix_owner
ALTER DEFAULT PRIVILEGES FOR ROLE akryonix_owner IN SCHEMA public
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO akryonix_app;

-- 11.3 Funciones SECURITY DEFINER: por defecto PUBLIC puede ejecutarlas.
--      Solo akryonix_app debe poder hacerlo.
DO $$
DECLARE
    fn RECORD;
BEGIN
    FOR fn IN
        SELECT p.oid::regprocedure AS name
        FROM pg_proc p
        JOIN pg_namespace n ON n.oid = p.pronamespace
        WHERE n.nspname = 'public'
          AND p.prosecdef
    LOOP
        EXECUTE format('REVOKE EXECUTE ON FUNCTION %s FROM PUBLIC', fn.name);
        EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO akryonix_app', fn.name);
        -- pg_temp al final: evita que un objeto temporal suplante a uno de public
        EXECUTE format('ALTER FUNCTION %s SET search_path = public, pg_temp', fn.name);
    END LOOP;
END $$;

-- Funciones futuras creadas por akryonix_owner: sin EXECUTE para PUBLIC,
-- solo para akryonix_app
ALTER DEFAULT PRIVILEGES FOR ROLE akryonix_owner IN SCHEMA public
    REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC;
ALTER DEFAULT PRIVILEGES FOR ROLE akryonix_owner IN SCHEMA public
    GRANT EXECUTE ON FUNCTIONS TO akryonix_app;

COMMIT;
