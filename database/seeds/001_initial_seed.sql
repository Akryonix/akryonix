-- =====================================================================
-- Akryonix - Seed Inicial de Catálogo SaaS (001_initial_seed.sql)
-- Idempotente: seguro para ejecutar múltiples veces.
-- =====================================================================

-- 1. Productos SaaS iniciales
INSERT INTO saas_products (code, name, description, is_active)
VALUES
    ('bot_ia', 'BotIA', 'Asistente conversacional de IA para WhatsApp con base de conocimiento, catálogo y CRM de leads.', TRUE)
ON CONFLICT (code) DO NOTHING;

-- 2. Planes SaaS base (trial_days es opcional por plan; 0 = sin trial)
INSERT INTO saas_plans (code, name, monthly_price_cents, max_users, trial_days, is_active)
VALUES
    ('starter', 'Starter', 2900, 2, 14, TRUE),
    ('growth', 'Growth', 7900, 5, 14, TRUE),
    ('pro', 'Pro', 19900, 15, 0, TRUE)
ON CONFLICT (code) DO NOTHING;

-- 3. Límites por defecto (pago y trial opcional) de BotIA en cada plan
INSERT INTO saas_plan_products (plan_id, product_id, limits, trial_limits, is_enabled)
SELECT
    p.id,
    pr.id,
    CASE p.code
        WHEN 'starter' THEN '{"max_channels": 1, "monthly_message_limit": 1000, "monthly_token_limit": 1000000}'::jsonb
        WHEN 'growth'  THEN '{"max_channels": 3, "monthly_message_limit": 5000, "monthly_token_limit": 5000000}'::jsonb
        WHEN 'pro'     THEN '{"max_channels": 10, "monthly_message_limit": 25000, "monthly_token_limit": 25000000}'::jsonb
        ELSE '{}'::jsonb
    END,
    CASE p.code
        WHEN 'starter' THEN '{"max_channels": 1, "trial_message_limit": 150, "trial_token_limit": 150000}'::jsonb
        WHEN 'growth'  THEN '{"max_channels": 1, "trial_message_limit": 300, "trial_token_limit": 300000}'::jsonb
        ELSE '{}'::jsonb
    END,
    TRUE
FROM saas_plans p
CROSS JOIN saas_products pr
WHERE pr.code = 'bot_ia'
ON CONFLICT (plan_id, product_id) DO NOTHING;
