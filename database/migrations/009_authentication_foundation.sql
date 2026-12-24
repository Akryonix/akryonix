-- =====================================================================
-- Akryonix - Fundación de autenticación multiempresa (ACR-INT-B2.1)
-- Requisitos: migraciones 001 a 008 aplicadas. PostgreSQL 16+.
--
-- Introduce una identidad global (auth_accounts) separada de las
-- membresías por negocio (users). Una cuenta puede pertenecer a varios
-- negocios con una única membresía por (cuenta, negocio).
--
--  * users.id y users.tenant_id se conservan intactos: siguen siendo el
--    identificador de membresía de las FKs compuestas existentes
--    (user_sessions, auth_tokens, invitations, conversations, ...).
--  * auth_accounts es la ÚNICA fuente de contraseña, estado de cuenta y
--    verificación de correo. Una membresía vinculada no puede conservar
--    password_hash (CHECK); las no vinculadas (fixtures o registros
--    heredados sin correo válido) no pueden autenticarse.
--  * La tabla de credenciales no es accesible para el rol de aplicación:
--    solo se opera mediante funciones SECURITY DEFINER estrechas.
--  * Las funciones heredadas auth_find_* dejan de ser ejecutables y las de
--    correo/identidad no devuelven filas: no son una vía alterna de
--    credenciales ni de autorización.
--
-- Se detiene sin cambios si dos usuarios comparten el mismo correo
-- normalizado (nunca se fusionan cuentas automáticamente).
--
-- La tabla y las funciones se crean con el ejecutor administrativo (el rol
-- akryonix_owner no tiene CREATE en public) y se transfieren al dueño al
-- final, como en 004 a 007. Todo ocurre en una sola transacción.
-- =====================================================================

BEGIN;

-- ---------------------------------------------------------------------
-- 1. Verificaciones previas: nada se modifica si hay ambigüedad.
-- ---------------------------------------------------------------------
DO $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM public.users
        GROUP BY lower(btrim(email))
        HAVING count(*) > 1
    ) THEN
        RAISE EXCEPTION
            'Existen usuarios con el mismo correo normalizado; resolverlos manualmente antes de migrar.'
            USING ERRCODE = '23505';
    END IF;
END;
$$;

-- ---------------------------------------------------------------------
-- 2. Cuentas globales
-- ---------------------------------------------------------------------
CREATE TABLE auth_accounts (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    email VARCHAR(255) NOT NULL,
    email_normalized VARCHAR(255) GENERATED ALWAYS AS (lower(btrim(email))) STORED,
    password_hash TEXT, -- Valor opaco; NULL para cuentas solo-OAuth. Nunca texto plano.
    email_verified_at TIMESTAMPTZ,
    status VARCHAR(20) NOT NULL DEFAULT 'active',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT uq_auth_accounts_email_normalized UNIQUE (email_normalized),
    CONSTRAINT ck_auth_accounts_status CHECK (status IN ('active', 'disabled')),
    CONSTRAINT ck_auth_accounts_email_trimmed CHECK (email = btrim(email)),
    CONSTRAINT ck_auth_accounts_email_format
        CHECK (email ~ '^[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+$'),
    CONSTRAINT ck_auth_accounts_password_hash
        CHECK (password_hash IS NULL OR char_length(password_hash) BETWEEN 1 AND 1024)
);

CREATE TRIGGER trg_auth_accounts_updated_at
    BEFORE UPDATE ON auth_accounts
    FOR EACH ROW EXECUTE FUNCTION set_updated_at();

-- El correo de la cuenta es inmutable en esta fundación: las membresías lo
-- replican y un cambio de correo requerirá su propio flujo verificado.
CREATE FUNCTION auth_accounts_forbid_email_change()
RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog, public, pg_temp
AS $$
BEGIN
    -- En un trigger BEFORE la columna generada aún no está recalculada: se compara el correo normalizado.
    IF lower(btrim(NEW.email)) IS DISTINCT FROM OLD.email_normalized THEN
        RAISE EXCEPTION 'El correo de una cuenta no puede modificarse.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_auth_accounts_forbid_email_change
    BEFORE UPDATE ON auth_accounts
    FOR EACH ROW EXECUTE FUNCTION auth_accounts_forbid_email_change();

-- ---------------------------------------------------------------------
-- 3. Membresías: vínculo opcional a la cuenta global
-- ---------------------------------------------------------------------
ALTER TABLE users
    ADD COLUMN account_id UUID REFERENCES auth_accounts(id) ON DELETE RESTRICT;

-- 3.1 Respaldo atómico: una cuenta por correo normalizado válido.
INSERT INTO auth_accounts (email, password_hash, email_verified_at)
SELECT btrim(u.email),
       NULLIF(u.password_hash, ''),
       CASE WHEN u.email_verified THEN u.updated_at END
FROM users u
WHERE btrim(u.email) ~ '^[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+$'
  AND char_length(btrim(u.email)) <= 255;

UPDATE users u
SET account_id = a.id
FROM auth_accounts a
WHERE a.email_normalized = lower(btrim(u.email));

-- 3.2 La contraseña pasa a vivir solo en la cuenta: se retira de la membresía vinculada.
UPDATE users SET password_hash = NULL WHERE account_id IS NOT NULL AND password_hash IS NOT NULL;

ALTER TABLE users
    ADD CONSTRAINT ck_users_no_membership_password
        CHECK (account_id IS NULL OR password_hash IS NULL);

-- 3.3 Unicidad: ya no es global por correo; una membresía por cuenta y negocio.
DROP INDEX uq_users_email_lower;
CREATE UNIQUE INDEX uq_users_tenant_email_lower ON users (tenant_id, lower(email));
CREATE UNIQUE INDEX uq_users_account_tenant ON users (account_id, tenant_id) WHERE account_id IS NOT NULL;
CREATE INDEX idx_users_account_id ON users (account_id) WHERE account_id IS NOT NULL;

-- 3.4 El correo de la membresía debe coincidir con el de su cuenta.
CREATE FUNCTION users_check_account_email()
RETURNS trigger
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
BEGIN
    IF NEW.account_id IS NOT NULL AND NOT EXISTS (
        SELECT 1
        FROM public.auth_accounts a
        WHERE a.id = NEW.account_id
          AND a.email_normalized = lower(btrim(NEW.email))
    ) THEN
        RAISE EXCEPTION 'La membresía no coincide con la cuenta indicada.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_users_check_account_email
    BEFORE INSERT OR UPDATE OF account_id, email ON users
    FOR EACH ROW EXECUTE FUNCTION users_check_account_email();

-- ---------------------------------------------------------------------
-- 4. Seguridad de la tabla de credenciales
-- ---------------------------------------------------------------------
ALTER TABLE auth_accounts ENABLE ROW LEVEL SECURITY; -- sin políticas: denegado salvo al dueño
REVOKE ALL ON auth_accounts FROM PUBLIC;

-- ---------------------------------------------------------------------
-- 5. Operaciones previas al tenant (SECURITY DEFINER, mínimas)
-- ---------------------------------------------------------------------

-- 5.1 Cuenta por correo normalizado (login). Devuelve el hash opaco para que el backend lo verifique.
CREATE FUNCTION auth_get_account_by_email(p_email TEXT)
RETURNS TABLE (
    account_id UUID,
    email VARCHAR(255),
    password_hash TEXT,
    email_verified_at TIMESTAMPTZ,
    status VARCHAR(20)
)
LANGUAGE plpgsql
STABLE
SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
BEGIN
    IF p_email IS NULL OR char_length(p_email) > 255 THEN
        RAISE EXCEPTION 'Correo no válido.' USING ERRCODE = '22023';
    END IF;

    RETURN QUERY
    SELECT a.id, a.email, a.password_hash, a.email_verified_at, a.status
    FROM public.auth_accounts a
    WHERE a.email_normalized = lower(btrim(p_email));
END;
$$;

-- 5.2 Membresías de una cuenta (solo las suyas).
CREATE FUNCTION auth_list_account_memberships(p_account_id UUID)
RETURNS TABLE (
    membership_id UUID,
    tenant_id UUID,
    tenant_name VARCHAR(160),
    tenant_status VARCHAR(30),
    role VARCHAR(40),
    is_active BOOLEAN
)
LANGUAGE plpgsql
STABLE
SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
BEGIN
    IF p_account_id IS NULL THEN
        RAISE EXCEPTION 'La cuenta es obligatoria.' USING ERRCODE = '22023';
    END IF;

    RETURN QUERY
    SELECT u.id, u.tenant_id, t.name, t.status, u.role, u.is_active
    FROM public.users u
    JOIN public.tenants t ON t.id = u.tenant_id
    WHERE u.account_id = p_account_id
    ORDER BY t.name, u.id;
END;
$$;

-- 5.3 Estado de autorización cuenta + negocio. Sin fila: no hay membresía.
CREATE FUNCTION auth_resolve_membership(p_account_id UUID, p_tenant_id UUID)
RETURNS TABLE (
    account_id UUID,
    account_status VARCHAR(20),
    email_verified BOOLEAN,
    membership_id UUID,
    tenant_id UUID,
    tenant_status VARCHAR(30),
    role VARCHAR(40),
    membership_active BOOLEAN
)
LANGUAGE plpgsql
STABLE
SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
BEGIN
    IF p_account_id IS NULL OR p_tenant_id IS NULL THEN
        RAISE EXCEPTION 'La cuenta y el negocio son obligatorios.' USING ERRCODE = '22023';
    END IF;

    RETURN QUERY
    SELECT a.id, a.status, a.email_verified_at IS NOT NULL, u.id, u.tenant_id, t.status, u.role, u.is_active
    FROM public.auth_accounts a
    JOIN public.users u ON u.account_id = a.id
    JOIN public.tenants t ON t.id = u.tenant_id
    WHERE a.id = p_account_id
      AND u.tenant_id = p_tenant_id;
END;
$$;

-- 5.4 Alta atómica de cuenta + negocio + membresía owner + suscripción.
--     Uso interno. No reutiliza cuentas existentes: un correo repetido falla
--     con 23505 y revierte todo (no quedan negocios huérfanos). Todos los
--     parámetros de suscripción son obligatorios: no hay valores comerciales por defecto.
CREATE FUNCTION auth_provision_business_owner(
    p_email TEXT,
    p_password_hash TEXT,
    p_email_verified_at TIMESTAMPTZ,
    p_full_name TEXT,
    p_phone TEXT,
    p_country TEXT,
    p_business_name TEXT,
    p_business_slug TEXT,
    p_plan_id UUID,
    p_subscription_status TEXT,
    p_trial_ends_at TIMESTAMPTZ,
    p_period_start TIMESTAMPTZ,
    p_period_end TIMESTAMPTZ
)
RETURNS TABLE (
    account_id UUID,
    tenant_id UUID,
    membership_id UUID
)
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
DECLARE
    v_account_id UUID;
    v_tenant_id UUID;
    v_membership_id UUID;
BEGIN
    IF p_email IS NULL OR btrim(p_email) = '' OR char_length(p_email) > 255
       OR p_full_name IS NULL OR btrim(p_full_name) = '' OR char_length(p_full_name) > 160
       OR p_business_name IS NULL OR btrim(p_business_name) = '' OR char_length(p_business_name) > 160
       OR p_business_slug IS NULL OR p_business_slug !~ '^[a-z0-9]+(-[a-z0-9]+)*$' OR char_length(p_business_slug) > 120
       OR p_plan_id IS NULL
       OR p_subscription_status IS NULL OR p_subscription_status NOT IN ('trialing', 'active')
       OR p_period_start IS NULL OR p_period_end IS NULL OR p_period_end <= p_period_start
       OR (p_subscription_status = 'trialing' AND p_trial_ends_at IS NULL)
       OR (p_phone IS NOT NULL AND char_length(p_phone) > 40)
       OR (p_country IS NOT NULL AND char_length(p_country) > 10) THEN
        RAISE EXCEPTION 'Parámetros de aprovisionamiento no válidos.' USING ERRCODE = '22023';
    END IF;

    IF NOT EXISTS (SELECT 1 FROM public.saas_plans sp WHERE sp.id = p_plan_id AND sp.is_active) THEN
        RAISE EXCEPTION 'El plan indicado no existe o no está activo.' USING ERRCODE = '23503';
    END IF;

    INSERT INTO public.auth_accounts (email, password_hash, email_verified_at)
    VALUES (btrim(p_email), p_password_hash, p_email_verified_at)
    RETURNING id INTO v_account_id;

    INSERT INTO public.tenants (name, slug)
    VALUES (btrim(p_business_name), p_business_slug)
    RETURNING id INTO v_tenant_id;

    INSERT INTO public.users (tenant_id, account_id, email, full_name, role, is_active, phone, country, email_verified)
    VALUES (v_tenant_id, v_account_id, btrim(p_email), btrim(p_full_name), 'owner', TRUE, p_phone, p_country,
            p_email_verified_at IS NOT NULL)
    RETURNING id INTO v_membership_id;

    INSERT INTO public.subscriptions (tenant_id, plan_id, status, trial_ends_at, current_period_start, current_period_end)
    VALUES (v_tenant_id, p_plan_id, p_subscription_status, p_trial_ends_at, p_period_start, p_period_end);

    RETURN QUERY SELECT v_account_id, v_tenant_id, v_membership_id;
END;
$$;

-- ---------------------------------------------------------------------
-- 6. Funciones heredadas: ya no son una vía de credenciales ni de autorización
-- ---------------------------------------------------------------------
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
SET search_path = pg_catalog, public, pg_temp
AS $$
    SELECT u.id, u.tenant_id, u.email, u.full_name, u.password_hash, u.email_verified, u.role, u.is_active
    FROM public.users u
    WHERE FALSE;
$$;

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
SET search_path = pg_catalog, public, pg_temp
AS $$
    SELECT u.id AS user_id, u.tenant_id, u.email, u.full_name, u.role, u.is_active
    FROM public.users u
    WHERE FALSE;
$$;

COMMENT ON FUNCTION auth_find_user_by_email(TEXT) IS
    'Obsoleta (009): no devuelve filas. Usar auth_get_account_by_email.';
COMMENT ON FUNCTION auth_find_user_by_identity(TEXT, TEXT) IS
    'Obsoleta (009): no devuelve filas. La identidad OAuth se rediseñará sobre cuentas globales.';

-- Las búsquedas por token apuntan a membresías sin comprobar el estado de la cuenta:
-- se retira su ejecución hasta que se rediseñen sobre cuentas globales.
REVOKE EXECUTE ON FUNCTION auth_find_user_by_email(TEXT) FROM PUBLIC, akryonix_app;
REVOKE EXECUTE ON FUNCTION auth_find_user_by_identity(TEXT, TEXT) FROM PUBLIC, akryonix_app;
REVOKE EXECUTE ON FUNCTION auth_find_session(TEXT) FROM PUBLIC, akryonix_app;
REVOKE EXECUTE ON FUNCTION auth_find_token(TEXT, TEXT) FROM PUBLIC, akryonix_app;
REVOKE EXECUTE ON FUNCTION auth_find_invitation(TEXT) FROM PUBLIC, akryonix_app;

-- ---------------------------------------------------------------------
-- 7. Propiedad y permisos
-- ---------------------------------------------------------------------
ALTER TABLE auth_accounts OWNER TO akryonix_owner;
ALTER FUNCTION auth_accounts_forbid_email_change() OWNER TO akryonix_owner;
ALTER FUNCTION users_check_account_email() OWNER TO akryonix_owner;
ALTER FUNCTION auth_get_account_by_email(TEXT) OWNER TO akryonix_owner;
ALTER FUNCTION auth_list_account_memberships(UUID) OWNER TO akryonix_owner;
ALTER FUNCTION auth_resolve_membership(UUID, UUID) OWNER TO akryonix_owner;
ALTER FUNCTION auth_provision_business_owner(
    TEXT, TEXT, TIMESTAMPTZ, TEXT, TEXT, TEXT, TEXT, TEXT, UUID, TEXT, TIMESTAMPTZ, TIMESTAMPTZ, TIMESTAMPTZ
) OWNER TO akryonix_owner;
ALTER FUNCTION auth_find_user_by_email(TEXT) OWNER TO akryonix_owner;
ALTER FUNCTION auth_find_user_by_identity(TEXT, TEXT) OWNER TO akryonix_owner;

REVOKE EXECUTE ON FUNCTION auth_accounts_forbid_email_change() FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION users_check_account_email() FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION auth_get_account_by_email(TEXT) FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION auth_list_account_memberships(UUID) FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION auth_resolve_membership(UUID, UUID) FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION auth_provision_business_owner(
    TEXT, TEXT, TIMESTAMPTZ, TEXT, TEXT, TEXT, TEXT, TEXT, UUID, TEXT, TIMESTAMPTZ, TIMESTAMPTZ, TIMESTAMPTZ
) FROM PUBLIC;

GRANT EXECUTE ON FUNCTION auth_get_account_by_email(TEXT) TO akryonix_app;
GRANT EXECUTE ON FUNCTION auth_list_account_memberships(UUID) TO akryonix_app;
GRANT EXECUTE ON FUNCTION auth_resolve_membership(UUID, UUID) TO akryonix_app;
GRANT EXECUTE ON FUNCTION auth_provision_business_owner(
    TEXT, TEXT, TIMESTAMPTZ, TEXT, TEXT, TEXT, TEXT, TEXT, UUID, TEXT, TIMESTAMPTZ, TIMESTAMPTZ, TIMESTAMPTZ
) TO akryonix_app;

COMMIT;
