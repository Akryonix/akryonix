-- =====================================================================
-- Akryonix - Esquema Inicial PostgreSQL (001_initial_schema.sql)
-- Requisitos: PostgreSQL 16+, extensiones pgcrypto y vector (pgvector)
-- =====================================================================

-- Extensiones requeridas
CREATE EXTENSION IF NOT EXISTS "pgcrypto";
CREATE EXTENSION IF NOT EXISTS "vector";

-- =====================================================================
-- 0. UTILIDADES: TRIGGER PARA updated_at
-- =====================================================================

CREATE OR REPLACE FUNCTION set_updated_at()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    NEW.updated_at = NOW();
    RETURN NEW;
END;
$$;

-- =====================================================================
-- 1. PLATAFORMA AKRYONIX: PRODUCTOS SAAS, PLANES, TENANTS Y USUARIOS
-- =====================================================================

CREATE TABLE saas_products (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    code VARCHAR(50) NOT NULL UNIQUE, -- ej. 'bot_ia', 'producto_b', 'producto_c'
    name VARCHAR(120) NOT NULL,
    description TEXT,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE saas_plans (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    code VARCHAR(50) NOT NULL UNIQUE, -- ej. 'starter', 'growth', 'pro'
    name VARCHAR(120) NOT NULL,
    monthly_price_cents INTEGER NOT NULL DEFAULT 0,
    max_users INTEGER NOT NULL DEFAULT 2,
    trial_days INTEGER NOT NULL DEFAULT 0, -- 0 = sin trial; editable por plan (ej. 7, 14)
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE saas_plan_products (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    plan_id UUID NOT NULL REFERENCES saas_plans(id) ON DELETE CASCADE,
    product_id UUID NOT NULL REFERENCES saas_products(id) ON DELETE CASCADE,
    limits JSONB NOT NULL DEFAULT '{}'::jsonb, -- ej. {"max_channels": 1, "monthly_message_limit": 1000, "monthly_token_limit": 1000000}
    trial_limits JSONB NOT NULL DEFAULT '{}'::jsonb, -- Límites opcionales durante status = 'trialing' (ej. {"max_channels": 1, "trial_message_limit": 150, "trial_token_limit": 150000})
    is_enabled BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (plan_id, product_id)
);

CREATE INDEX idx_saas_plan_products_plan ON saas_plan_products(plan_id);

CREATE TABLE tenants (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name VARCHAR(160) NOT NULL,
    slug VARCHAR(120) NOT NULL UNIQUE,
    status VARCHAR(30) NOT NULL DEFAULT 'active', -- 'active', 'suspended', 'trial'
    meta_business_id VARCHAR(100),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE subscriptions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    plan_id UUID NOT NULL REFERENCES saas_plans(id),
    status VARCHAR(30) NOT NULL DEFAULT 'active', -- 'trialing', 'active', 'past_due', 'canceled'
    trial_ends_at TIMESTAMPTZ, -- Opcional: NULL si la suscripción inicia sin trial
    current_period_start TIMESTAMPTZ NOT NULL,
    current_period_end TIMESTAMPTZ NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_subscriptions_tenant_status ON subscriptions(tenant_id, status);
CREATE UNIQUE INDEX uq_subscriptions_tenant_active
    ON subscriptions(tenant_id)
    WHERE status IN ('active', 'trialing');

CREATE TABLE tenant_product_overrides (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    product_id UUID NOT NULL REFERENCES saas_products(id) ON DELETE CASCADE,
    custom_limits JSONB NOT NULL DEFAULT '{}'::jsonb,
    is_enabled BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, product_id)
);

CREATE TABLE users (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    email VARCHAR(255) NOT NULL UNIQUE,
    full_name VARCHAR(160) NOT NULL,
    password_hash TEXT, -- Nullable para usuarios registrados vía OAuth (Google / Facebook)
    email_verified BOOLEAN NOT NULL DEFAULT FALSE,
    avatar_url TEXT,
    role VARCHAR(40) NOT NULL DEFAULT 'user', -- 'owner', 'admin', 'user'
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_users_tenant_id ON users(tenant_id);

CREATE TABLE user_identities (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    user_id UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    provider VARCHAR(30) NOT NULL, -- 'google', 'facebook'
    provider_user_id VARCHAR(255) NOT NULL,
    provider_email VARCHAR(255),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (provider, provider_user_id),
    UNIQUE (user_id, provider)
);

CREATE INDEX idx_user_identities_tenant_user ON user_identities(tenant_id, user_id);

-- =====================================================================
-- 2. BOT IA: CANALES, CONFIGURACIÓN, CONOCIMIENTO Y CATÁLOGO
-- =====================================================================

CREATE TABLE channels (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    channel_type VARCHAR(40) NOT NULL DEFAULT 'whatsapp', -- 'whatsapp', 'instagram', 'messenger'
    external_account_id VARCHAR(150) NOT NULL,
    display_name VARCHAR(160),
    encrypted_access_token TEXT NOT NULL,
    webhook_verify_token VARCHAR(255),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (channel_type, external_account_id)
);

CREATE INDEX idx_channels_tenant_type ON channels(tenant_id, channel_type);

CREATE TABLE bot_configs (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    channel_id UUID REFERENCES channels(id) ON DELETE CASCADE,
    name VARCHAR(120) NOT NULL DEFAULT 'Default Bot',
    system_prompt TEXT NOT NULL,
    tone VARCHAR(60) NOT NULL DEFAULT 'friendly',
    llm_provider VARCHAR(50) NOT NULL DEFAULT 'gemini',
    llm_model VARCHAR(100) NOT NULL DEFAULT 'gemini-2.5-flash',
    handoff_rules JSONB NOT NULL DEFAULT '{}'::jsonb,
    business_hours JSONB NOT NULL DEFAULT '{}'::jsonb,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_bot_configs_tenant_active ON bot_configs(tenant_id, is_active);

CREATE TABLE knowledge_items (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    category VARCHAR(50) NOT NULL DEFAULT 'faq', -- 'faq', 'policy', 'doc'
    title VARCHAR(200),
    content TEXT NOT NULL,
    metadata JSONB NOT NULL DEFAULT '{}'::jsonb,
    embedding vector(1536), -- En Gemini (gemini-embedding-001) configurar outputDimensionality = 1536
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_knowledge_items_tenant_active ON knowledge_items(tenant_id, is_active);
CREATE INDEX idx_knowledge_items_embedding_hnsw
    ON knowledge_items USING hnsw (embedding vector_cosine_ops);

CREATE TABLE products (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    sku VARCHAR(80),
    name VARCHAR(200) NOT NULL,
    description TEXT,
    price_cents INTEGER NOT NULL DEFAULT 0,
    currency VARCHAR(10) NOT NULL DEFAULT 'USD',
    stock_quantity INTEGER NOT NULL DEFAULT 0,
    attributes JSONB NOT NULL DEFAULT '{}'::jsonb,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, sku)
);

CREATE INDEX idx_products_tenant_active ON products(tenant_id, is_active);
CREATE INDEX idx_products_attributes_gin ON products USING gin (attributes);

-- =====================================================================
-- 3. BOT IA: CONTACTOS, CONVERSACIONES, MENSAJES Y LEADS (CRM)
-- =====================================================================

CREATE TABLE contacts (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    channel_id UUID NOT NULL REFERENCES channels(id) ON DELETE CASCADE,
    external_user_id VARCHAR(150) NOT NULL,
    full_name VARCHAR(160),
    phone VARCHAR(40),
    email VARCHAR(255),
    metadata JSONB NOT NULL DEFAULT '{}'::jsonb,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, channel_id, external_user_id)
);

CREATE INDEX idx_contacts_tenant_phone ON contacts(tenant_id, phone);

CREATE TABLE conversations (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    channel_id UUID NOT NULL REFERENCES channels(id) ON DELETE CASCADE,
    contact_id UUID NOT NULL REFERENCES contacts(id) ON DELETE CASCADE,
    assigned_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
    status VARCHAR(30) NOT NULL DEFAULT 'bot', -- 'bot', 'human', 'closed'
    last_inbound_at TIMESTAMPTZ,
    last_message_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_conversations_tenant_status_activity
    ON conversations(tenant_id, status, last_message_at DESC);
CREATE INDEX idx_conversations_tenant_contact
    ON conversations(tenant_id, contact_id);
CREATE UNIQUE INDEX uq_conversations_open_contact
    ON conversations(tenant_id, channel_id, contact_id)
    WHERE status IN ('bot', 'human');

CREATE TABLE messages (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    conversation_id UUID NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
    direction VARCHAR(20) NOT NULL, -- 'inbound', 'outbound'
    sender_type VARCHAR(20) NOT NULL DEFAULT 'contact', -- 'contact', 'bot', 'human', 'system'
    message_type VARCHAR(30) NOT NULL DEFAULT 'text', -- 'text', 'image', 'template', 'audio'
    content TEXT,
    media_url TEXT,
    external_message_id VARCHAR(200),
    status VARCHAR(30) NOT NULL DEFAULT 'received', -- 'queued', 'sent', 'delivered', 'read', 'failed'
    input_tokens INTEGER NOT NULL DEFAULT 0,
    output_tokens INTEGER NOT NULL DEFAULT 0,
    estimated_cost_micros BIGINT NOT NULL DEFAULT 0,
    raw_payload JSONB,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX uq_messages_tenant_external_id
    ON messages(tenant_id, external_message_id)
    WHERE external_message_id IS NOT NULL;

CREATE INDEX idx_messages_tenant_conv_created
    ON messages(tenant_id, conversation_id, created_at ASC);

CREATE TABLE leads (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    contact_id UUID NOT NULL REFERENCES contacts(id) ON DELETE CASCADE,
    conversation_id UUID REFERENCES conversations(id) ON DELETE SET NULL,
    assigned_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
    source VARCHAR(50) NOT NULL DEFAULT 'whatsapp_bot', -- 'whatsapp_bot', 'web_service', 'manual'
    stage VARCHAR(40) NOT NULL DEFAULT 'new', -- 'new', 'qualified', 'proposal', 'won', 'lost'
    estimated_value_cents INTEGER NOT NULL DEFAULT 0,
    currency VARCHAR(10) NOT NULL DEFAULT 'USD',
    notes TEXT,
    metadata JSONB NOT NULL DEFAULT '{}'::jsonb,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_leads_tenant_stage ON leads(tenant_id, stage);
CREATE INDEX idx_leads_tenant_contact ON leads(tenant_id, contact_id);

-- =====================================================================
-- 4. COLA DE TRABAJOS Y MÉTRICAS DIARIAS DE CONSUMO POR PRODUCTO
-- =====================================================================

CREATE TABLE jobs (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    product_code VARCHAR(50) NOT NULL DEFAULT 'bot_ia',
    job_type VARCHAR(60) NOT NULL, -- 'process_inbound_message', 'send_outbound_message'
    payload JSONB NOT NULL,
    status VARCHAR(25) NOT NULL DEFAULT 'pending', -- 'pending', 'processing', 'completed', 'failed'
    attempts INTEGER NOT NULL DEFAULT 0,
    max_attempts INTEGER NOT NULL DEFAULT 5,
    available_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    locked_at TIMESTAMPTZ,
    last_error TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_jobs_poll_pending
    ON jobs(available_at ASC, created_at ASC)
    WHERE status = 'pending';
CREATE INDEX idx_jobs_processing_locked
    ON jobs(locked_at ASC)
    WHERE status = 'processing';
CREATE INDEX idx_jobs_tenant_status ON jobs(tenant_id, status);

CREATE TABLE usage_daily (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id UUID NOT NULL REFERENCES tenants(id) ON DELETE CASCADE,
    product_code VARCHAR(50) NOT NULL DEFAULT 'bot_ia',
    usage_date DATE NOT NULL,
    inbound_messages INTEGER NOT NULL DEFAULT 0,
    outbound_messages INTEGER NOT NULL DEFAULT 0,
    total_tokens BIGINT NOT NULL DEFAULT 0,
    estimated_cost_micros BIGINT NOT NULL DEFAULT 0,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (tenant_id, product_code, usage_date)
);

-- =====================================================================
-- 5. TRIGGERS AUTOMÁTICOS DE updated_at
-- =====================================================================

DO $$
DECLARE
    tbl TEXT;
    updated_at_tables TEXT[] := ARRAY[
        'saas_products', 'saas_plans', 'saas_plan_products', 'tenants',
        'subscriptions', 'tenant_product_overrides', 'users', 'user_identities',
        'channels', 'bot_configs', 'knowledge_items', 'products',
        'contacts', 'conversations', 'leads', 'jobs', 'usage_daily'
    ];
BEGIN
    FOREACH tbl IN ARRAY updated_at_tables LOOP
        EXECUTE format(
            'DROP TRIGGER IF EXISTS trg_%I_updated_at ON %I;
             CREATE TRIGGER trg_%I_updated_at
             BEFORE UPDATE ON %I
             FOR EACH ROW
             EXECUTE FUNCTION set_updated_at();',
            tbl, tbl, tbl, tbl
        );
    END LOOP;
END $$;

-- =====================================================================
-- 6. ROW-LEVEL SECURITY (RLS) PARA AISLAMIENTO DE TENANTS
-- =====================================================================

-- Nota: el usuario de BD de la aplicación NO debe tener permisos de superuser ni BYPASSRLS.
-- Antes de operar en cada transacción/request, ejecutar:
-- SELECT set_config('app.current_tenant', '<tenant_uuid>', true);

ALTER TABLE subscriptions ENABLE ROW LEVEL SECURITY;
ALTER TABLE tenant_product_overrides ENABLE ROW LEVEL SECURITY;
ALTER TABLE users ENABLE ROW LEVEL SECURITY;
ALTER TABLE user_identities ENABLE ROW LEVEL SECURITY;
ALTER TABLE channels ENABLE ROW LEVEL SECURITY;
ALTER TABLE bot_configs ENABLE ROW LEVEL SECURITY;
ALTER TABLE knowledge_items ENABLE ROW LEVEL SECURITY;
ALTER TABLE products ENABLE ROW LEVEL SECURITY;
ALTER TABLE contacts ENABLE ROW LEVEL SECURITY;
ALTER TABLE conversations ENABLE ROW LEVEL SECURITY;
ALTER TABLE messages ENABLE ROW LEVEL SECURITY;
ALTER TABLE leads ENABLE ROW LEVEL SECURITY;
ALTER TABLE jobs ENABLE ROW LEVEL SECURITY;
ALTER TABLE usage_daily ENABLE ROW LEVEL SECURITY;

DO $$
DECLARE
    tbl TEXT;
    tenant_tables TEXT[] := ARRAY[
        'subscriptions', 'tenant_product_overrides', 'users', 'user_identities',
        'channels', 'bot_configs', 'knowledge_items', 'products', 'contacts',
        'conversations', 'messages', 'leads', 'jobs', 'usage_daily'
    ];
BEGIN
    FOREACH tbl IN ARRAY tenant_tables LOOP
        EXECUTE format(
            'DROP POLICY IF EXISTS tenant_isolation_policy ON %I;
             CREATE POLICY tenant_isolation_policy ON %I
             USING (tenant_id = NULLIF(current_setting(''app.current_tenant'', true), '''')::uuid)
             WITH CHECK (tenant_id = NULLIF(current_setting(''app.current_tenant'', true), '''')::uuid);',
            tbl, tbl
        );
    END LOOP;
END $$;

-- =====================================================================
-- 7. FUNCIONES SECURITY DEFINER PARA OPERACIONES PRE-TENANT
-- =====================================================================

-- 7.1 Buscar usuario por email durante login tradicional
CREATE OR REPLACE FUNCTION auth_find_user_by_email(p_email TEXT)
RETURNS TABLE (
    id UUID,
    tenant_id UUID,
    email VARCHAR(255),
    full_name VARCHAR(160),
    password_hash TEXT,
    email_verified BOOLEAN,
    role VARCHAR(40),
    is_active BOOLEAN
)
LANGUAGE sql
SECURITY DEFINER
SET search_path = public
AS $$
    SELECT u.id, u.tenant_id, u.email, u.full_name, u.password_hash, u.email_verified, u.role, u.is_active
    FROM users u
    WHERE LOWER(u.email) = LOWER(p_email)
    LIMIT 1;
$$;

-- 7.2 Buscar usuario por identidad OAuth (Google / Facebook)
CREATE OR REPLACE FUNCTION auth_find_user_by_identity(p_provider TEXT, p_provider_user_id TEXT)
RETURNS TABLE (
    user_id UUID,
    tenant_id UUID,
    email VARCHAR(255),
    full_name VARCHAR(160),
    role VARCHAR(40),
    is_active BOOLEAN
)
LANGUAGE sql
SECURITY DEFINER
SET search_path = public
AS $$
    SELECT u.id AS user_id, u.tenant_id, u.email, u.full_name, u.role, u.is_active
    FROM user_identities ui
    JOIN users u ON u.id = ui.user_id
    WHERE ui.provider = p_provider
      AND ui.provider_user_id = p_provider_user_id
    LIMIT 1;
$$;

-- 7.3 Resolver tenant_id desde un webhook entrante de canal (ej. WhatsApp phone_number_id)
CREATE OR REPLACE FUNCTION resolve_channel_tenant(p_channel_type TEXT, p_external_account_id TEXT)
RETURNS TABLE (
    channel_id UUID,
    tenant_id UUID,
    is_active BOOLEAN
)
LANGUAGE sql
SECURITY DEFINER
SET search_path = public
AS $$
    SELECT c.id AS channel_id, c.tenant_id, c.is_active
    FROM channels c
    WHERE c.channel_type = p_channel_type
      AND c.external_account_id = p_external_account_id
    LIMIT 1;
$$;

-- 7.4 Tomar el siguiente trabajo pendiente en la cola (FOR UPDATE SKIP LOCKED)
CREATE OR REPLACE FUNCTION claim_next_job(p_product_code TEXT DEFAULT NULL)
RETURNS SETOF jobs
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    claimed_job jobs%ROWTYPE;
BEGIN
    SELECT j.*
    INTO claimed_job
    FROM jobs j
    WHERE j.status = 'pending'
      AND j.available_at <= NOW()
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
