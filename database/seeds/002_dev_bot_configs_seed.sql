-- =====================================================================
-- Akryonix - Seed de desarrollo: bots de ejemplo (002_dev_bot_configs_seed.sql)
--
-- SOLO PARA DESARROLLO Y PRUEBAS. No ejecutar en producción.
--
-- Crea tres negocios de ejemplo, cada uno con un canal de WhatsApp ficticio
-- y su bot activo, para probar las reglas de horario (business_hours):
--   * Quito    -> America/Guayaquil (UTC-5, sin horario de verano)
--   * Caracas  -> America/Caracas   (UTC-4, sin horario de verano)
--   * Santiago -> America/Santiago  (UTC-4 / UTC-3 con horario de verano)
--
-- Requisitos: migraciones 001 y 002 aplicadas y seed 001 (planes SaaS).
-- Ejecutar con el usuario administrador (igual que las migraciones):
--   psql "$DATABASE_URL" -f database/seeds/002_dev_bot_configs_seed.sql
--
-- Idempotente: usa UUIDs fijos y ON CONFLICT, se puede ejecutar varias veces.
-- Se ejecuta como akryonix_owner (dueño de las tablas), por eso el RLS no
-- bloquea los INSERT de varios tenants en una misma transacción.
-- =====================================================================

BEGIN;

SET ROLE akryonix_owner;

-- ---------------------------------------------------------------------
-- 1. Tenants (negocios de ejemplo)
-- ---------------------------------------------------------------------
INSERT INTO tenants (id, name, slug, status)
VALUES
    ('00000000-0000-4000-a000-000000000001', 'Demo Quito',    'demo-quito',    'active'),
    ('00000000-0000-4000-a000-000000000002', 'Demo Caracas',  'demo-caracas',  'active'),
    ('00000000-0000-4000-a000-000000000003', 'Demo Santiago', 'demo-santiago', 'active')
ON CONFLICT (id) DO NOTHING;

-- ---------------------------------------------------------------------
-- 2. Suscripciones activas al plan Starter
--    (el worker valida que el tenant tenga una suscripción activa)
-- ---------------------------------------------------------------------
INSERT INTO subscriptions (tenant_id, plan_id, status, current_period_start, current_period_end)
SELECT t.id, p.id, 'active', NOW(), NOW() + INTERVAL '1 month'
FROM tenants t
CROSS JOIN saas_plans p
WHERE p.code = 'starter'
  AND t.id IN (
      '00000000-0000-4000-a000-000000000001',
      '00000000-0000-4000-a000-000000000002',
      '00000000-0000-4000-a000-000000000003'
  )
ON CONFLICT (tenant_id) WHERE status IN ('active', 'trialing') DO NOTHING;

-- ---------------------------------------------------------------------
-- 3. Canales de WhatsApp ficticios (uno por negocio)
--    external_account_id y encrypted_access_token son valores de prueba:
--    no corresponden a ningún número real de Meta.
-- ---------------------------------------------------------------------
INSERT INTO channels (id, tenant_id, channel_type, external_account_id, display_name,
                      encrypted_access_token, connection_status)
VALUES
    ('00000000-0000-4000-b000-000000000001', '00000000-0000-4000-a000-000000000001',
     'whatsapp', 'dev-phone-ec-001', 'WhatsApp Quito',    'dev-placeholder-token', 'connected'),
    ('00000000-0000-4000-b000-000000000002', '00000000-0000-4000-a000-000000000002',
     'whatsapp', 'dev-phone-ve-001', 'WhatsApp Caracas',  'dev-placeholder-token', 'connected'),
    ('00000000-0000-4000-b000-000000000003', '00000000-0000-4000-a000-000000000003',
     'whatsapp', 'dev-phone-cl-001', 'WhatsApp Santiago', 'dev-placeholder-token', 'connected')
ON CONFLICT (id) DO NOTHING;

-- ---------------------------------------------------------------------
-- 4. Bots (bot_configs): uno activo por canal
-- ---------------------------------------------------------------------
INSERT INTO bot_configs (id, tenant_id, channel_id, name, system_prompt, tone,
                         enabled_tools, handoff_rules, business_hours)
VALUES
    -- Quito: lunes a viernes 08:00-18:00, sábado 09:00-13:00
    ('00000000-0000-4000-c000-000000000001',
     '00000000-0000-4000-a000-000000000001',
     '00000000-0000-4000-b000-000000000001',
     'Bot Quito',
     'Eres el asistente virtual de Demo Quito. Responde de forma breve y amable sobre productos, precios y horarios.',
     'friendly',
     '{"catalog": true, "leads": true, "faq": true, "handoff": true}',
     '{"keywords": ["asesor", "humano", "persona"], "max_bot_turns": 10}',
     '{
        "time_zone": "America/Guayaquil",
        "mode": "handoff_only",
        "days": {
          "monday":    [{"open": "08:00", "close": "18:00"}],
          "tuesday":   [{"open": "08:00", "close": "18:00"}],
          "wednesday": [{"open": "08:00", "close": "18:00"}],
          "thursday":  [{"open": "08:00", "close": "18:00"}],
          "friday":    [{"open": "08:00", "close": "18:00"}],
          "saturday":  [{"open": "09:00", "close": "13:00"}]
        },
        "out_of_hours_message": "Atendemos de lunes a viernes de 8:00 a 18:00 y sábados de 9:00 a 13:00 (hora de Ecuador)."
      }'),

    -- Caracas: lunes a viernes 08:00-18:00
    ('00000000-0000-4000-c000-000000000002',
     '00000000-0000-4000-a000-000000000002',
     '00000000-0000-4000-b000-000000000002',
     'Bot Caracas',
     'Eres el asistente virtual de Demo Caracas. Responde de forma breve y amable sobre productos, precios y horarios.',
     'friendly',
     '{"catalog": true, "leads": true, "faq": true, "handoff": true}',
     '{"keywords": ["asesor", "humano", "persona"], "max_bot_turns": 10}',
     '{
        "time_zone": "America/Caracas",
        "mode": "handoff_only",
        "days": {
          "monday":    [{"open": "08:00", "close": "18:00"}],
          "tuesday":   [{"open": "08:00", "close": "18:00"}],
          "wednesday": [{"open": "08:00", "close": "18:00"}],
          "thursday":  [{"open": "08:00", "close": "18:00"}],
          "friday":    [{"open": "08:00", "close": "18:00"}]
        },
        "out_of_hours_message": "Atendemos de lunes a viernes de 8:00 a 18:00 (hora de Venezuela)."
      }'),

    -- Santiago: lunes a viernes 08:00-18:00
    ('00000000-0000-4000-c000-000000000003',
     '00000000-0000-4000-a000-000000000003',
     '00000000-0000-4000-b000-000000000003',
     'Bot Santiago',
     'Eres el asistente virtual de Demo Santiago. Responde de forma breve y amable sobre productos, precios y horarios.',
     'friendly',
     '{"catalog": true, "leads": true, "faq": true, "handoff": true}',
     '{"keywords": ["asesor", "humano", "persona"], "max_bot_turns": 10}',
     '{
        "time_zone": "America/Santiago",
        "mode": "handoff_only",
        "days": {
          "monday":    [{"open": "08:00", "close": "18:00"}],
          "tuesday":   [{"open": "08:00", "close": "18:00"}],
          "wednesday": [{"open": "08:00", "close": "18:00"}],
          "thursday":  [{"open": "08:00", "close": "18:00"}],
          "friday":    [{"open": "08:00", "close": "18:00"}]
        },
        "out_of_hours_message": "Atendemos de lunes a viernes de 8:00 a 18:00 (hora de Chile)."
      }')
ON CONFLICT (id) DO NOTHING;

RESET ROLE;

COMMIT;
