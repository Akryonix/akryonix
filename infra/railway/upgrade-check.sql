-- Comprobaciones de catálogo para cada estado admitido. Se ejecutan antes y después del lote.
DO $check$
DECLARE
    prefix integer;
    migration record;
    claimed boolean;
    app_oid oid := to_regrole('akryonix_api');
    ledger_oid oid := 'public.akryonix_applied_sql'::regclass;
BEGIN
    IF NOT EXISTS (
        SELECT FROM pg_attribute AS a JOIN pg_index AS i ON i.indrelid = a.attrelid
        WHERE a.attrelid = ledger_oid AND a.attname = 'file_name' AND a.attnotnull AND NOT a.attisdropped
            AND a.atttypid = 'text'::regtype AND i.indisprimary AND i.indisvalid
            AND i.indnkeyatts = 1 AND i.indkey[0] = a.attnum
    ) OR NOT EXISTS (
        SELECT FROM pg_attribute
        WHERE attrelid = ledger_oid AND attname = 'applied_at' AND atttypid = 'timestamptz'::regtype
            AND attnotnull AND atthasdef AND NOT attisdropped
    ) THEN
        RAISE EXCEPTION 'La estructura del ledger original no es válida.';
    END IF;

    SELECT count(*) INTO prefix
    FROM public.akryonix_applied_sql AS ledger
    JOIN pg_temp.upgrade_expected AS expected USING (file_name);

    IF prefix < 3 OR
        EXISTS (SELECT FROM public.akryonix_applied_sql AS ledger
            LEFT JOIN pg_temp.upgrade_expected AS expected USING (file_name)
            WHERE (expected.version IS NULL AND ledger.file_name NOT LIKE 'seeds/%.sql')
                OR expected.version > prefix OR ledger.applied_at IS NULL) OR
        EXISTS (SELECT FROM public.akryonix_applied_sql GROUP BY file_name HAVING count(*) > 1) THEN
        RAISE EXCEPTION 'El ledger no contiene un prefijo válido de las migraciones 001–013.';
    END IF;

    IF NOT EXISTS (SELECT FROM pg_roles WHERE oid = app_oid AND rolcanlogin
            AND NOT rolsuper AND NOT rolbypassrls AND NOT rolcreaterole AND NOT rolcreatedb)
        OR NOT pg_has_role(app_oid, to_regrole('akryonix_app'), 'MEMBER')
        OR pg_has_role(app_oid, to_regrole('akryonix_owner'), 'MEMBER') THEN
        RAISE EXCEPTION 'El rol existente akryonix_api no satisface los requisitos de aislamiento.';
    END IF;

    FOR migration IN
        WITH columns AS (
            SELECT attrelid, attname FROM pg_attribute WHERE attnum > 0 AND NOT attisdropped
        ), routines(version, names) AS (VALUES
            (9, ARRAY['auth_get_account_by_email', 'auth_list_account_memberships', 'auth_resolve_membership',
                'auth_provision_business_owner']),
            (10, ARRAY['auth_create_session', 'auth_get_session', 'auth_rotate_refresh_token', 'auth_select_tenant',
                'auth_revoke_session', 'auth_issue_account_token', 'auth_verify_email', 'auth_reset_password',
                'auth_get_account_summary']),
            (11, ARRAY['auth_get_login_account', 'auth_create_verified_session']),
            (12, ARRAY['auth_google_create_login_challenge', 'auth_google_create_link_challenge', 'auth_google_login',
                'auth_google_link']),
            (13, ARRAY['products_guard_item_type'])
        ), checks(version, evidence) AS (VALUES
            (1, ARRAY[to_regclass('public.tenants') IS NOT NULL, to_regclass('public.users') IS NOT NULL,
                to_regclass('public.products') IS NOT NULL, to_regclass('public.jobs') IS NOT NULL,
                to_regclass('public.messages') IS NOT NULL,
                (SELECT count(*) = 2 FROM pg_extension WHERE extname IN ('pgcrypto', 'vector'))]),
            (2, ARRAY[to_regclass('public.webhook_events') IS NOT NULL,
                to_regclass('public.knowledge_documents') IS NOT NULL, to_regclass('public.user_sessions') IS NOT NULL,
                to_regprocedure('public.release_stale_jobs(interval)') IS NOT NULL]),
            (3, ARRAY[EXISTS (SELECT FROM pg_constraint WHERE conrelid = to_regclass('public.channels')
                AND conname = 'ck_channels_type' AND pg_get_constraintdef(oid) LIKE '%telegram%')]),
            (4, ARRAY[EXISTS (SELECT FROM columns WHERE attrelid = to_regclass('public.webhook_events')
                AND attname = 'telegram_update_id'), to_regclass('public.uq_webhook_events_telegram_update') IS NOT NULL,
                EXISTS (SELECT FROM pg_constraint WHERE conrelid = to_regclass('public.webhook_events')
                    AND conname = 'ck_webhook_events_telegram_update_id_required')]),
            (5, ARRAY[to_regclass('public.telegram_inbound_processing') IS NOT NULL,
                to_regclass('public.uq_messages_tenant_id') IS NOT NULL,
                to_regclass('public.uq_webhook_events_tenant_id') IS NOT NULL]),
            (6, ARRAY[to_regclass('public.telegram_outbound_deliveries') IS NOT NULL,
                to_regclass('public.uq_telegram_inbound_processing_tenant_id') IS NOT NULL]),
            (7, ARRAY[to_regprocedure('public.claim_next_job_restricted(text,text[],uuid[])') IS NOT NULL]),
            (8, ARRAY[EXISTS (SELECT FROM columns WHERE attrelid = to_regclass('public.products') AND attname = 'item_type'),
                EXISTS (SELECT FROM columns WHERE attrelid = to_regclass('public.users') AND attname = 'phone'),
                EXISTS (SELECT FROM columns WHERE attrelid = to_regclass('public.users') AND attname = 'country')]),
            (9, ARRAY[to_regclass('public.auth_accounts') IS NOT NULL,
                EXISTS (SELECT FROM columns WHERE attrelid = to_regclass('public.users') AND attname = 'account_id')]),
            (10, ARRAY[to_regclass('public.auth_sessions') IS NOT NULL,
                to_regclass('public.auth_refresh_tokens') IS NOT NULL, to_regclass('public.auth_account_tokens') IS NOT NULL]),
            (11, ARRAY[EXISTS (SELECT FROM columns WHERE attrelid = to_regclass('public.auth_accounts')
                AND attname = 'credential_version')]),
            (12, ARRAY[to_regclass('public.auth_google_identities') IS NOT NULL,
                to_regclass('public.auth_google_challenges') IS NOT NULL]),
            (13, ARRAY[to_regclass('public.orders') IS NOT NULL, to_regclass('public.order_items') IS NOT NULL,
                to_regclass('public.inventory_movements') IS NOT NULL,
                EXISTS (SELECT FROM pg_constraint WHERE conrelid = to_regclass('public.products')
                    AND conname = 'uq_products_tenant_id')])
        )
        SELECT version, evidence FROM checks
        UNION ALL
        SELECT r.version, ARRAY(SELECT EXISTS (SELECT FROM pg_proc AS p
            WHERE p.pronamespace = 'public'::regnamespace AND p.proname = name) FROM unnest(r.names) AS name)
        FROM routines AS r
        ORDER BY version
    LOOP
        claimed := migration.version <= prefix;
        IF (claimed AND false = ANY(migration.evidence)) OR (NOT claimed AND true = ANY(migration.evidence)) THEN
            RAISE EXCEPTION 'El esquema y el ledger discrepan en la migración %.', lpad(migration.version::text, 3, '0');
        END IF;
    END LOOP;

    IF EXISTS (
        SELECT FROM pg_class AS c
        WHERE c.oid = ANY(ARRAY[
            to_regclass('public.users'), to_regclass('public.products'), to_regclass('public.jobs'),
            to_regclass('public.webhook_events'), to_regclass('public.telegram_inbound_processing'),
            to_regclass('public.telegram_outbound_deliveries'), to_regclass('public.auth_accounts'),
            to_regclass('public.auth_sessions'), to_regclass('public.auth_refresh_tokens'),
            to_regclass('public.auth_account_tokens'), to_regclass('public.auth_google_identities'),
            to_regclass('public.auth_google_challenges'), to_regclass('public.orders'),
            to_regclass('public.order_items'), to_regclass('public.inventory_movements')])
          AND (NOT c.relrowsecurity OR pg_has_role(app_oid, c.relowner, 'MEMBER')
              OR (c.relname LIKE 'auth_%' AND (has_table_privilege(app_oid, c.oid, 'SELECT, INSERT, UPDATE, DELETE')
                  OR EXISTS (SELECT FROM pg_policy WHERE polrelid = c.oid)))
              OR (c.relname NOT LIKE 'auth_%' AND (
                  NOT EXISTS (SELECT FROM pg_policy WHERE polrelid = c.oid AND polname = 'tenant_isolation_policy')
                  OR EXISTS (SELECT FROM pg_policy WHERE polrelid = c.oid AND polname <> 'tenant_isolation_policy'))))
    ) THEN
        RAISE EXCEPTION 'El RLS o los permisos de las tablas operativas no coinciden con el esquema piloto.';
    END IF;

    -- Pedidos e inventario (013): el libro es append-only para la aplicación y la clasificación de artículos
    -- con pedidos pendientes está protegida por un trigger habilitado.
    IF prefix >= 13 AND (
        has_table_privilege(app_oid, to_regclass('public.inventory_movements'), 'UPDATE')
        OR has_table_privilege(app_oid, to_regclass('public.inventory_movements'), 'DELETE')
        OR has_table_privilege(app_oid, to_regclass('public.inventory_movements'), 'TRUNCATE')
        OR NOT has_table_privilege(app_oid, to_regclass('public.inventory_movements'), 'SELECT, INSERT')
        OR NOT has_table_privilege(app_oid, to_regclass('public.orders'), 'SELECT, INSERT, UPDATE, DELETE')
        OR NOT has_table_privilege(app_oid, to_regclass('public.order_items'), 'SELECT, INSERT, UPDATE, DELETE')
    ) THEN
        RAISE EXCEPTION 'Los permisos de pedidos e inventario no coinciden con la migración 013.';
    END IF;

    IF prefix >= 13 AND NOT EXISTS (
        SELECT FROM pg_trigger AS t JOIN pg_proc AS p ON p.oid = t.tgfoid
        WHERE t.tgrelid = to_regclass('public.products') AND t.tgname = 'trg_products_guard_item_type'
            AND NOT t.tgisinternal AND t.tgenabled = 'O'
            AND p.proname = 'products_guard_item_type' AND p.prosecdef AND p.proowner = to_regrole('akryonix_owner')
            AND NOT EXISTS (SELECT FROM aclexplode(coalesce(p.proacl, acldefault('f', p.proowner)))
                WHERE grantee = 0 AND privilege_type = 'EXECUTE')
    ) THEN
        RAISE EXCEPTION 'La protección de clasificación de artículos de la migración 013 no es válida.';
    END IF;

    IF prefix >= 7 AND NOT EXISTS (
        SELECT FROM pg_proc AS p
        WHERE p.oid = to_regprocedure('public.claim_next_job_restricted(text,text[],uuid[])')
            AND p.prosecdef AND p.proowner = to_regrole('akryonix_owner')
            AND 'search_path=pg_catalog, public, pg_temp' = ANY(p.proconfig)
            AND has_function_privilege(app_oid, p.oid, 'EXECUTE')
            AND NOT EXISTS (SELECT FROM aclexplode(coalesce(p.proacl, acldefault('f', p.proowner)))
                WHERE grantee = 0 AND privilege_type = 'EXECUTE')
    ) THEN
        RAISE EXCEPTION 'Los permisos del claim restringido de Telegram no son válidos.';
    END IF;
END
$check$;
