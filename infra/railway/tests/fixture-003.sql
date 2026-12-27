-- Datos sintéticos del esquema original. La entrada de seed simula el ledger legado.
INSERT INTO akryonix_applied_sql(file_name, applied_at) VALUES ('seeds/001_initial_seed.sql', '2026-01-01 UTC');
INSERT INTO saas_products(code, name) VALUES ('bot_ia', 'Bot de ensayo');
INSERT INTO tenants(id, name, slug) VALUES
    ('10000000-0000-0000-0000-000000000001', 'Piloto', 'piloto'),
    ('10000000-0000-0000-0000-000000000002', 'Fuera del piloto', 'externo');
INSERT INTO users(id, tenant_id, email, full_name, password_hash, email_verified, role) VALUES
    ('20000000-0000-0000-0000-000000000001', '10000000-0000-0000-0000-000000000001',
     'Owner@sample.test', 'Dueño de ensayo', 'hash-sintetico', true, 'owner');
INSERT INTO products(id, tenant_id, sku, name, price_cents, stock_quantity, attributes) VALUES
    ('30000000-0000-0000-0000-000000000001', '10000000-0000-0000-0000-000000000001',
     'legacy-service', 'Servicio piloto', 2900, 7, '{"item_type":"service"}'),
    ('30000000-0000-0000-0000-000000000002', '10000000-0000-0000-0000-000000000002',
     'other-stock', 'Producto externo', 1200, 5, '{}');
INSERT INTO channels(id, tenant_id, channel_type, external_account_id, encrypted_access_token) VALUES
    ('40000000-0000-0000-0000-000000000001', '10000000-0000-0000-0000-000000000001',
     'telegram', 'fixture-bot', 'dato-sintetico');
INSERT INTO webhook_events(id, tenant_id, channel_id, event_type, payload, payload_hash) VALUES
    ('50000000-0000-0000-0000-000000000001', '10000000-0000-0000-0000-000000000001',
     '40000000-0000-0000-0000-000000000001', 'telegram_update', '{"update_id":42}', repeat('a', 64));
INSERT INTO jobs(id, tenant_id, job_type, payload, available_at) VALUES
    ('60000000-0000-0000-0000-000000000001', '10000000-0000-0000-0000-000000000001',
     'process_webhook_event', '{}', '2026-01-01 UTC'),
    ('60000000-0000-0000-0000-000000000002', '10000000-0000-0000-0000-000000000002',
     'process_webhook_event', '{}', '2025-01-01 UTC'),
    ('60000000-0000-0000-0000-000000000003', '10000000-0000-0000-0000-000000000001',
     'process_knowledge_document', '{}', '2025-01-01 UTC');
