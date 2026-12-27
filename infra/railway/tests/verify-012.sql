BEGIN;
DO $verify$
BEGIN
    IF (SELECT count(*) FROM akryonix_applied_sql) <> 13
       OR (SELECT count(*) FROM akryonix_applied_sql WHERE applied_at = '2026-01-01 UTC') <> 4
       OR NOT EXISTS (SELECT FROM webhook_events WHERE id = '50000000-0000-0000-0000-000000000001'
           AND payload = '{"update_id":42}' AND telegram_update_id = 42)
       OR NOT EXISTS (SELECT FROM channels WHERE id = '40000000-0000-0000-0000-000000000001'
           AND external_account_id = 'fixture-bot' AND channel_type = 'telegram')
       OR NOT EXISTS (SELECT FROM products WHERE id = '30000000-0000-0000-0000-000000000001'
           AND item_type = 'service' AND price_cents = 2900 AND stock_quantity = 0)
       OR NOT EXISTS (SELECT FROM products WHERE id = '30000000-0000-0000-0000-000000000002'
           AND item_type = 'product' AND price_cents = 1200 AND stock_quantity = 5)
       OR NOT EXISTS (SELECT FROM users AS u JOIN auth_accounts AS a ON a.id = u.account_id
           WHERE u.id = '20000000-0000-0000-0000-000000000001' AND u.role = 'owner'
           AND u.password_hash IS NULL AND a.password_hash = 'hash-sintetico'
           AND a.email_normalized = 'owner@sample.test' AND a.email_verified_at IS NOT NULL) THEN
        RAISE EXCEPTION 'No se conservaron correctamente los datos o el ledger.';
    END IF;
END
$verify$;

SET LOCAL ROLE akryonix_api;
SET LOCAL app.current_tenant = '10000000-0000-0000-0000-000000000001';
DO $verify$
BEGIN
    IF (SELECT count(*) FROM products) <> 1 OR EXISTS (SELECT FROM products WHERE sku = 'other-stock') THEN
        RAISE EXCEPTION 'RLS permitió leer el catálogo de otro negocio.';
    END IF;
    IF NOT EXISTS (SELECT FROM auth_get_login_account('owner@sample.test') WHERE credential_version = 1)
        OR has_table_privilege(current_user, 'public.auth_accounts', 'SELECT')
        OR has_table_privilege(current_user, 'public.auth_google_challenges', 'SELECT')
        OR NOT EXISTS (SELECT FROM pg_proc WHERE pronamespace = 'public'::regnamespace
            AND proname = 'auth_google_login' AND prosecdef AND has_function_privilege(current_user, oid, 'EXECUTE'))
        OR EXISTS (SELECT FROM pg_proc WHERE pronamespace = 'public'::regnamespace
            AND proname = 'auth_create_session' AND has_function_privilege(current_user, oid, 'EXECUTE')) THEN
        RAISE EXCEPTION 'El contrato o los permisos de autenticación no coinciden.';
    END IF;
    IF NOT EXISTS (SELECT FROM claim_next_job_restricted('bot_ia', ARRAY['process_webhook_event'],
        ARRAY['10000000-0000-0000-0000-000000000001'::uuid])
        WHERE id = '60000000-0000-0000-0000-000000000001' AND status = 'processing') THEN
        RAISE EXCEPTION 'El claim restringido no tomó el job Telegram del piloto.';
    END IF;
END
$verify$;
RESET ROLE;
DO $verify$
BEGIN
    IF (SELECT count(*) FROM jobs WHERE status = 'pending' AND attempts = 0) <> 2 THEN
        RAISE EXCEPTION 'El claim modificó jobs ajenos al alcance.';
    END IF;
END
$verify$;
ROLLBACK;
