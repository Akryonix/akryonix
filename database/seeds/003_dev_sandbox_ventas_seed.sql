-- =====================================================================
-- Akryonix - Seed del sandbox de ventas
--
-- SOLO PARA DESARROLLO Y PRUEBAS. No ejecutar en produccion.
-- Requisitos: migraciones 001, 002 y 003, y seed 001 aplicados.
-- Idempotente: usa UUID fijos y ON CONFLICT.
-- =====================================================================

BEGIN;

SET ROLE akryonix_owner;

INSERT INTO tenants (id, name, slug, status)
VALUES (
    '00000000-0000-4000-a100-000000000001',
    'Sandbox Ventas',
    'sandbox-ventas',
    'active'
)
ON CONFLICT (id) DO UPDATE SET
    name = EXCLUDED.name,
    slug = EXCLUDED.slug,
    status = EXCLUDED.status;

INSERT INTO subscriptions (
    id,
    tenant_id,
    plan_id,
    status,
    current_period_start,
    current_period_end
)
SELECT
    '00000000-0000-4000-a200-000000000001',
    '00000000-0000-4000-a100-000000000001',
    plan.id,
    'active',
    NOW(),
    NOW() + INTERVAL '1 month'
FROM saas_plans AS plan
WHERE plan.code = 'starter'
ON CONFLICT (tenant_id) WHERE status IN ('active', 'trialing') DO UPDATE SET
    plan_id = EXCLUDED.plan_id,
    status = EXCLUDED.status,
    current_period_start = EXCLUDED.current_period_start,
    current_period_end = EXCLUDED.current_period_end;

INSERT INTO channels (
    id,
    tenant_id,
    channel_type,
    external_account_id,
    display_name,
    encrypted_access_token,
    connection_status,
    is_active
)
VALUES (
    '00000000-0000-4000-b100-000000000001',
    '00000000-0000-4000-a100-000000000001',
    'telegram',
    'sandbox-telegram-sales',
    'Telegram Sandbox Ventas',
    'dev-placeholder-token-not-a-real-secret',
    'connected',
    TRUE
)
ON CONFLICT (id) DO UPDATE SET
    display_name = EXCLUDED.display_name,
    connection_status = EXCLUDED.connection_status,
    is_active = EXCLUDED.is_active;

INSERT INTO bot_configs (
    id,
    tenant_id,
    channel_id,
    name,
    system_prompt,
    tone,
    llm_provider,
    llm_model,
    enabled_tools,
    handoff_rules,
    business_hours,
    is_active
)
VALUES (
    '00000000-0000-4000-c100-000000000001',
    '00000000-0000-4000-a100-000000000001',
    '00000000-0000-4000-b100-000000000001',
    'Bot Ventas Sandbox',
    'Eres el asistente de ventas de Sandbox Ventas. Responde con claridad y usa el catalogo disponible.',
    'friendly',
    'gemini',
    'gemini-3.5-flash-lite',
    '{"catalog": true, "leads": true, "faq": true, "handoff": true}',
    '{}',
    '{}',
    TRUE
)
ON CONFLICT (id) DO UPDATE SET
    name = EXCLUDED.name,
    system_prompt = EXCLUDED.system_prompt,
    tone = EXCLUDED.tone,
    llm_provider = EXCLUDED.llm_provider,
    llm_model = EXCLUDED.llm_model,
    enabled_tools = EXCLUDED.enabled_tools,
    handoff_rules = EXCLUDED.handoff_rules,
    business_hours = EXCLUDED.business_hours,
    is_active = EXCLUDED.is_active;

INSERT INTO products (
    id,
    tenant_id,
    sku,
    name,
    description,
    price_cents,
    currency,
    stock_quantity,
    attributes,
    is_active
)
VALUES
    (
        '00000000-0000-4000-d100-000000000001',
        '00000000-0000-4000-a100-000000000001',
        'PAN-CAMPO',
        'Pan de campo',
        'Pan artesanal de masa madre.',
        350,
        'USD',
        20,
        '{"weight_grams": 500}',
        TRUE
    ),
    (
        '00000000-0000-4000-d100-000000000002',
        '00000000-0000-4000-a100-000000000001',
        'CROISSANT',
        'Croissant de mantequilla',
        'Croissant artesanal horneado cada manana.',
        225,
        'USD',
        30,
        '{}',
        TRUE
    ),
    (
        '00000000-0000-4000-d100-000000000003',
        '00000000-0000-4000-a100-000000000001',
        'BROWNIE',
        'Brownie de chocolate',
        'Brownie individual con chocolate oscuro.',
        275,
        'USD',
        15,
        '{"contains_nuts": false}',
        TRUE
    )
ON CONFLICT (id) DO UPDATE SET
    sku = EXCLUDED.sku,
    name = EXCLUDED.name,
    description = EXCLUDED.description,
    price_cents = EXCLUDED.price_cents,
    currency = EXCLUDED.currency,
    stock_quantity = EXCLUDED.stock_quantity,
    attributes = EXCLUDED.attributes,
    is_active = EXCLUDED.is_active;

RESET ROLE;

COMMIT;
