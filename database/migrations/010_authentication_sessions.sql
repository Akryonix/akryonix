-- =====================================================================
-- Akryonix - Sesiones de autenticación y tokens de cuenta (ACR-INT-B2.2)
-- Requisitos: migraciones 001 a 009 aplicadas. PostgreSQL 16+.
--
-- Persistencia a nivel de CUENTA GLOBAL (auth_accounts) para:
--   * auth_sessions        sesiones con expiración absoluta y revocación.
--   * auth_refresh_tokens  refresh tokens rotativos con historial de consumo
--                          (detección de reutilización por familia = sesión).
--   * auth_account_tokens  tokens de verificación de correo y de recuperación
--                          de contraseña (un solo uso).
--
--  * Solo se guardan hashes SHA-256 de tokens opacos de alta entropía.
--  * Las tablas heredadas user_sessions, auth_tokens e invitations no se
--    modifican ni se reutilizan: sus tokens no son válidos en el mecanismo
--    nuevo (las funciones auth_find_* siguen sin ser ejecutables, ver 009).
--  * Las tablas no son accesibles para el rol de aplicación (RLS activo sin
--    políticas y sin GRANT); solo se opera mediante funciones SECURITY
--    DEFINER estrechas. Todas las transiciones de estado son atómicas.
--  * La revocación de una sesión es irreversible (trigger).
--
-- Tablas y funciones se crean con el ejecutor administrativo y se
-- transfieren a akryonix_owner al final, como en 009. Una sola transacción.
-- =====================================================================

BEGIN;

-- ---------------------------------------------------------------------
-- 1. Sesiones
-- ---------------------------------------------------------------------
CREATE TABLE auth_sessions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    account_id UUID NOT NULL REFERENCES auth_accounts (id) ON DELETE CASCADE,
    selected_tenant_id UUID,
    selected_membership_id UUID,
    -- Se incrementa en cada selección de negocio; invalida JWT de selecciones anteriores.
    selection_version INTEGER NOT NULL DEFAULT 0,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    expires_at TIMESTAMPTZ NOT NULL,
    revoked_at TIMESTAMPTZ,
    revoked_reason VARCHAR(40),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT ck_auth_sessions_expiry CHECK (expires_at > created_at),
    CONSTRAINT ck_auth_sessions_selection CHECK (
        (selected_tenant_id IS NULL AND selected_membership_id IS NULL)
        OR (selected_tenant_id IS NOT NULL AND selected_membership_id IS NOT NULL)
    ),
    CONSTRAINT ck_auth_sessions_revocation CHECK (
        (revoked_at IS NULL AND revoked_reason IS NULL)
        OR (revoked_at IS NOT NULL AND revoked_reason IN ('logout', 'replay', 'password_reset', 'denied', 'admin'))
    ),
    CONSTRAINT fk_auth_sessions_membership
        FOREIGN KEY (selected_tenant_id, selected_membership_id)
        REFERENCES users (tenant_id, id)
        ON DELETE SET NULL (selected_tenant_id, selected_membership_id)
);

CREATE INDEX idx_auth_sessions_account ON auth_sessions (account_id);

-- ---------------------------------------------------------------------
-- 2. Refresh tokens rotativos (familia = sesión)
-- ---------------------------------------------------------------------
CREATE TABLE auth_refresh_tokens (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    session_id UUID NOT NULL REFERENCES auth_sessions (id) ON DELETE CASCADE,
    token_hash TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    expires_at TIMESTAMPTZ NOT NULL,
    consumed_at TIMESTAMPTZ,
    replaced_by_id UUID REFERENCES auth_refresh_tokens (id),
    CONSTRAINT uq_auth_refresh_tokens_hash UNIQUE (token_hash),
    CONSTRAINT ck_auth_refresh_tokens_hash CHECK (token_hash ~ '^[0-9a-f]{64}$'),
    CONSTRAINT ck_auth_refresh_tokens_expiry CHECK (expires_at > created_at),
    CONSTRAINT ck_auth_refresh_tokens_replacement CHECK (replaced_by_id IS NULL OR consumed_at IS NOT NULL)
);

-- Como máximo un refresh token vigente (sin consumir) por sesión: garantiza que dos
-- refrescos concurrentes no puedan emitir dos reemplazos válidos.
CREATE UNIQUE INDEX uq_auth_refresh_tokens_one_live_per_session
    ON auth_refresh_tokens (session_id) WHERE consumed_at IS NULL;

-- ---------------------------------------------------------------------
-- 3. Tokens de verificación de correo y recuperación de contraseña
-- ---------------------------------------------------------------------
CREATE TABLE auth_account_tokens (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    account_id UUID NOT NULL REFERENCES auth_accounts (id) ON DELETE CASCADE,
    purpose VARCHAR(30) NOT NULL,
    token_hash TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    expires_at TIMESTAMPTZ NOT NULL,
    used_at TIMESTAMPTZ,
    superseded_at TIMESTAMPTZ,
    CONSTRAINT uq_auth_account_tokens_hash UNIQUE (token_hash),
    CONSTRAINT ck_auth_account_tokens_hash CHECK (token_hash ~ '^[0-9a-f]{64}$'),
    CONSTRAINT ck_auth_account_tokens_purpose CHECK (purpose IN ('verify_email', 'reset_password')),
    CONSTRAINT ck_auth_account_tokens_expiry CHECK (expires_at > created_at)
);

-- Un solo token pendiente por cuenta y propósito.
CREATE UNIQUE INDEX uq_auth_account_tokens_one_pending
    ON auth_account_tokens (account_id, purpose)
    WHERE used_at IS NULL AND superseded_at IS NULL;

-- ---------------------------------------------------------------------
-- 4. Permisos: RLS sin políticas y sin acceso directo para la aplicación
-- ---------------------------------------------------------------------
ALTER TABLE auth_sessions ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth_refresh_tokens ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth_account_tokens ENABLE ROW LEVEL SECURITY;

REVOKE ALL ON auth_sessions, auth_refresh_tokens, auth_account_tokens FROM PUBLIC;

CREATE TRIGGER trg_auth_sessions_updated_at
    BEFORE UPDATE ON auth_sessions
    FOR EACH ROW EXECUTE FUNCTION set_updated_at();

-- La revocación es irreversible: ninguna transición puede "resucitar" una sesión.
CREATE FUNCTION auth_sessions_forbid_unrevoke() RETURNS trigger
LANGUAGE plpgsql
SET search_path = pg_catalog, public, pg_temp
AS $$
BEGIN
    IF OLD.revoked_at IS NOT NULL AND (NEW.revoked_at IS DISTINCT FROM OLD.revoked_at
        OR NEW.revoked_reason IS DISTINCT FROM OLD.revoked_reason) THEN
        RAISE EXCEPTION 'Una sesión revocada no puede modificarse.' USING ERRCODE = '23514';
    END IF;
    IF NEW.account_id IS DISTINCT FROM OLD.account_id OR NEW.expires_at IS DISTINCT FROM OLD.expires_at THEN
        RAISE EXCEPTION 'La cuenta y la expiración de una sesión son inmutables.' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_auth_sessions_forbid_unrevoke
    BEFORE UPDATE ON auth_sessions
    FOR EACH ROW EXECUTE FUNCTION auth_sessions_forbid_unrevoke();

-- ---------------------------------------------------------------------
-- 5. Funciones SECURITY DEFINER
--    Todas reciben el instante (p_now) desde la aplicación y usan objetos
--    calificados con esquema.
-- ---------------------------------------------------------------------

-- 5.1 Crea la sesión con su primer refresh token. Solo cuentas activas y verificadas.
--     Si se indica negocio, la membresía debe ser elegible.
CREATE FUNCTION auth_create_session(
    p_account_id UUID,
    p_refresh_hash TEXT,
    p_now TIMESTAMPTZ,
    p_expires_at TIMESTAMPTZ,
    p_tenant_id UUID
)
RETURNS TABLE (session_id UUID, selected_tenant_id UUID, selected_membership_id UUID, selection_version INTEGER)
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
DECLARE
    v_session UUID := gen_random_uuid();
    v_membership UUID;
BEGIN
    IF p_account_id IS NULL OR p_refresh_hash IS NULL OR p_now IS NULL OR p_expires_at IS NULL
       OR p_expires_at <= p_now THEN
        RAISE EXCEPTION 'Parámetros de sesión inválidos.' USING ERRCODE = '22023';
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM public.auth_accounts a
        WHERE a.id = p_account_id AND a.status = 'active' AND a.email_verified_at IS NOT NULL
    ) THEN
        RETURN;
    END IF;

    IF p_tenant_id IS NOT NULL THEN
        SELECT u.id INTO v_membership
        FROM public.users u
        JOIN public.tenants t ON t.id = u.tenant_id
        WHERE u.account_id = p_account_id AND u.tenant_id = p_tenant_id
          AND u.is_active AND t.status = 'active';
        IF v_membership IS NULL THEN
            RETURN;
        END IF;
    END IF;

    INSERT INTO public.auth_sessions (id, account_id, selected_tenant_id, selected_membership_id,
                                      selection_version, created_at, expires_at)
    VALUES (v_session, p_account_id, CASE WHEN v_membership IS NULL THEN NULL ELSE p_tenant_id END,
            v_membership, 0, p_now, p_expires_at);

    INSERT INTO public.auth_refresh_tokens (session_id, token_hash, created_at, expires_at)
    VALUES (v_session, p_refresh_hash, p_now, p_expires_at);

    RETURN QUERY
    SELECT s.id, s.selected_tenant_id, s.selected_membership_id, s.selection_version
    FROM public.auth_sessions s WHERE s.id = v_session;
END;
$$;

-- 5.2 Estado vigente de una sesión (se consulta en cada petición autenticada).
--     No devuelve filas si la sesión no existe, está revocada o expirada, o si la
--     cuenta está deshabilitada o sin verificar.
CREATE FUNCTION auth_get_session(p_session_id UUID, p_account_id UUID, p_now TIMESTAMPTZ)
RETURNS TABLE (session_id UUID, account_id UUID, selected_tenant_id UUID, selected_membership_id UUID,
               selection_version INTEGER)
LANGUAGE sql
STABLE
SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
    SELECT s.id, s.account_id, s.selected_tenant_id, s.selected_membership_id, s.selection_version
    FROM public.auth_sessions s
    JOIN public.auth_accounts a ON a.id = s.account_id
    WHERE s.id = p_session_id
      AND s.account_id = p_account_id
      AND s.revoked_at IS NULL
      AND s.expires_at > p_now
      AND a.status = 'active'
      AND a.email_verified_at IS NOT NULL;
$$;

-- 5.3 Rota el refresh token de forma atómica. Resultado en status:
--     'rotated' | 'invalid' | 'replayed' (familia revocada) | 'expired' | 'denied'.
--     Bloquea primero la sesión y luego el token: logout y reset solo bloquean la
--     sesión, de modo que no hay ciclos de bloqueo ni "resurrección" posible.
CREATE FUNCTION auth_rotate_refresh_token(
    p_old_hash TEXT,
    p_new_hash TEXT,
    p_now TIMESTAMPTZ
)
RETURNS TABLE (status TEXT, session_id UUID, account_id UUID, selected_tenant_id UUID,
               selected_membership_id UUID, selection_version INTEGER, expires_at TIMESTAMPTZ)
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
DECLARE
    v_session_id UUID;
    v_token public.auth_refresh_tokens%ROWTYPE;
    v_session public.auth_sessions%ROWTYPE;
    v_new UUID := gen_random_uuid();
    v_eligible BOOLEAN;
BEGIN
    IF p_old_hash IS NULL OR p_new_hash IS NULL OR p_now IS NULL THEN
        RAISE EXCEPTION 'Parámetros de refresco inválidos.' USING ERRCODE = '22023';
    END IF;

    SELECT t.session_id INTO v_session_id FROM public.auth_refresh_tokens t WHERE t.token_hash = p_old_hash;
    IF v_session_id IS NULL THEN
        RETURN QUERY SELECT 'invalid'::TEXT, NULL::UUID, NULL::UUID, NULL::UUID, NULL::UUID, NULL::INTEGER,
                            NULL::TIMESTAMPTZ;
        RETURN;
    END IF;

    SELECT * INTO v_session FROM public.auth_sessions s WHERE s.id = v_session_id FOR UPDATE;
    SELECT * INTO v_token FROM public.auth_refresh_tokens t WHERE t.token_hash = p_old_hash FOR UPDATE;

    IF v_session.revoked_at IS NOT NULL THEN
        RETURN QUERY SELECT 'expired'::TEXT, v_session.id, v_session.account_id, NULL::UUID, NULL::UUID,
                            NULL::INTEGER, NULL::TIMESTAMPTZ;
        RETURN;
    END IF;

    IF v_token.consumed_at IS NOT NULL THEN
        -- Reutilización de un token ya consumido: se revoca toda la familia.
        UPDATE public.auth_sessions SET revoked_at = p_now, revoked_reason = 'replay' WHERE id = v_session.id;
        RETURN QUERY SELECT 'replayed'::TEXT, v_session.id, v_session.account_id, NULL::UUID, NULL::UUID,
                            NULL::INTEGER, NULL::TIMESTAMPTZ;
        RETURN;
    END IF;

    IF v_session.expires_at <= p_now OR v_token.expires_at <= p_now THEN
        RETURN QUERY SELECT 'expired'::TEXT, v_session.id, v_session.account_id, NULL::UUID, NULL::UUID,
                            NULL::INTEGER, NULL::TIMESTAMPTZ;
        RETURN;
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM public.auth_accounts a
        WHERE a.id = v_session.account_id AND a.status = 'active' AND a.email_verified_at IS NOT NULL
    ) THEN
        UPDATE public.auth_sessions SET revoked_at = p_now, revoked_reason = 'denied' WHERE id = v_session.id;
        RETURN QUERY SELECT 'denied'::TEXT, v_session.id, v_session.account_id, NULL::UUID, NULL::UUID,
                            NULL::INTEGER, NULL::TIMESTAMPTZ;
        RETURN;
    END IF;

    -- Se vuelve a leer la membresía: si dejó de ser elegible, la sesión conserva solo la cuenta.
    IF v_session.selected_tenant_id IS NOT NULL THEN
        SELECT EXISTS (
            SELECT 1 FROM public.users u
            JOIN public.tenants t ON t.id = u.tenant_id
            WHERE u.id = v_session.selected_membership_id AND u.account_id = v_session.account_id
              AND u.tenant_id = v_session.selected_tenant_id AND u.is_active AND t.status = 'active'
        ) INTO v_eligible;
        IF NOT v_eligible THEN
            UPDATE public.auth_sessions
            SET selected_tenant_id = NULL, selected_membership_id = NULL,
                selection_version = auth_sessions.selection_version + 1
            WHERE id = v_session.id
            RETURNING * INTO v_session;
        END IF;
    END IF;

    UPDATE public.auth_refresh_tokens SET consumed_at = p_now WHERE id = v_token.id;
    INSERT INTO public.auth_refresh_tokens (id, session_id, token_hash, created_at, expires_at)
    VALUES (v_new, v_session.id, p_new_hash, p_now, v_session.expires_at);
    UPDATE public.auth_refresh_tokens SET replaced_by_id = v_new WHERE id = v_token.id;

    RETURN QUERY SELECT 'rotated'::TEXT, v_session.id, v_session.account_id, v_session.selected_tenant_id,
                        v_session.selected_membership_id, v_session.selection_version, v_session.expires_at;
END;
$$;

-- 5.4 Selecciona el negocio de la sesión tras validar la membresía contra la base.
CREATE FUNCTION auth_select_tenant(
    p_session_id UUID,
    p_account_id UUID,
    p_tenant_id UUID,
    p_now TIMESTAMPTZ
)
RETURNS TABLE (membership_id UUID, selection_version INTEGER)
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
DECLARE
    v_membership UUID;
    v_version INTEGER;
BEGIN
    IF p_session_id IS NULL OR p_account_id IS NULL OR p_tenant_id IS NULL OR p_now IS NULL THEN
        RAISE EXCEPTION 'Parámetros de selección inválidos.' USING ERRCODE = '22023';
    END IF;

    PERFORM 1 FROM public.auth_sessions s
    WHERE s.id = p_session_id AND s.account_id = p_account_id
      AND s.revoked_at IS NULL AND s.expires_at > p_now
    FOR UPDATE;
    IF NOT FOUND THEN
        RETURN;
    END IF;

    SELECT u.id INTO v_membership
    FROM public.users u
    JOIN public.tenants t ON t.id = u.tenant_id
    JOIN public.auth_accounts a ON a.id = u.account_id
    WHERE u.account_id = p_account_id AND u.tenant_id = p_tenant_id
      AND u.is_active AND t.status = 'active'
      AND a.status = 'active' AND a.email_verified_at IS NOT NULL;
    IF v_membership IS NULL THEN
        RETURN;
    END IF;

    UPDATE public.auth_sessions
    SET selected_tenant_id = p_tenant_id, selected_membership_id = v_membership,
        selection_version = auth_sessions.selection_version + 1
    WHERE id = p_session_id
    RETURNING auth_sessions.selection_version INTO v_version;

    RETURN QUERY SELECT v_membership, v_version;
END;
$$;

-- 5.5 Logout: revoca la sesión (idempotente). Devuelve true solo si la revocó esta llamada.
CREATE FUNCTION auth_revoke_session(p_session_id UUID, p_account_id UUID, p_now TIMESTAMPTZ)
RETURNS BOOLEAN
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
DECLARE
    v_count INTEGER;
BEGIN
    UPDATE public.auth_sessions
    SET revoked_at = p_now, revoked_reason = 'logout'
    WHERE id = p_session_id AND account_id = p_account_id AND revoked_at IS NULL;
    GET DIAGNOSTICS v_count = ROW_COUNT;
    RETURN v_count > 0;
END;
$$;

-- 5.6 Emite un token de cuenta (verificación o recuperación), sustituyendo el pendiente.
--     Devuelve false, sin emitir, si el intervalo mínimo desde la última emisión no ha
--     transcurrido o la cuenta no es elegible (limitación de emisión).
CREATE FUNCTION auth_issue_account_token(
    p_account_id UUID,
    p_purpose TEXT,
    p_token_hash TEXT,
    p_now TIMESTAMPTZ,
    p_expires_at TIMESTAMPTZ,
    p_min_interval_seconds INTEGER
)
RETURNS BOOLEAN
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
DECLARE
    v_account public.auth_accounts%ROWTYPE;
    v_last TIMESTAMPTZ;
BEGIN
    IF p_account_id IS NULL OR p_purpose NOT IN ('verify_email', 'reset_password') OR p_token_hash IS NULL
       OR p_now IS NULL OR p_expires_at IS NULL OR p_expires_at <= p_now
       OR p_min_interval_seconds IS NULL OR p_min_interval_seconds < 0 THEN
        RAISE EXCEPTION 'Parámetros de token inválidos.' USING ERRCODE = '22023';
    END IF;

    SELECT * INTO v_account FROM public.auth_accounts a WHERE a.id = p_account_id FOR UPDATE;
    IF NOT FOUND OR v_account.status <> 'active' THEN
        RETURN FALSE;
    END IF;
    IF p_purpose = 'verify_email' AND v_account.email_verified_at IS NOT NULL THEN
        RETURN FALSE;
    END IF;

    SELECT max(t.created_at) INTO v_last
    FROM public.auth_account_tokens t WHERE t.account_id = p_account_id AND t.purpose = p_purpose;
    IF v_last IS NOT NULL AND v_last > p_now - make_interval(secs => p_min_interval_seconds) THEN
        RETURN FALSE;
    END IF;

    UPDATE public.auth_account_tokens
    SET superseded_at = p_now
    WHERE account_id = p_account_id AND purpose = p_purpose AND used_at IS NULL AND superseded_at IS NULL;

    INSERT INTO public.auth_account_tokens (account_id, purpose, token_hash, created_at, expires_at)
    VALUES (p_account_id, p_purpose, p_token_hash, p_now, p_expires_at);
    RETURN TRUE;
END;
$$;

-- 5.7 Consume un token de verificación y marca el correo como verificado (atómico).
CREATE FUNCTION auth_verify_email(p_token_hash TEXT, p_now TIMESTAMPTZ)
RETURNS UUID
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
DECLARE
    v_account UUID;
BEGIN
    UPDATE public.auth_account_tokens t
    SET used_at = p_now
    WHERE t.token_hash = p_token_hash AND t.purpose = 'verify_email'
      AND t.used_at IS NULL AND t.superseded_at IS NULL AND t.expires_at > p_now
      AND EXISTS (SELECT 1 FROM public.auth_accounts a WHERE a.id = t.account_id AND a.status = 'active')
    RETURNING t.account_id INTO v_account;

    IF v_account IS NULL THEN
        RETURN NULL;
    END IF;

    UPDATE public.auth_accounts
    SET email_verified_at = COALESCE(email_verified_at, p_now)
    WHERE id = v_account;
    RETURN v_account;
END;
$$;

-- 5.8 Restablece la contraseña con un token de recuperación (atómico): consume el token,
--     cambia el hash y revoca TODAS las sesiones de la cuenta. No crea sesión.
CREATE FUNCTION auth_reset_password(p_token_hash TEXT, p_new_password_hash TEXT, p_now TIMESTAMPTZ)
RETURNS UUID
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
DECLARE
    v_account UUID;
BEGIN
    IF p_new_password_hash IS NULL OR length(p_new_password_hash) NOT BETWEEN 1 AND 1024 THEN
        RAISE EXCEPTION 'Credencial inválida.' USING ERRCODE = '22023';
    END IF;

    UPDATE public.auth_account_tokens t
    SET used_at = p_now
    WHERE t.token_hash = p_token_hash AND t.purpose = 'reset_password'
      AND t.used_at IS NULL AND t.superseded_at IS NULL AND t.expires_at > p_now
      AND EXISTS (SELECT 1 FROM public.auth_accounts a WHERE a.id = t.account_id AND a.status = 'active')
    RETURNING t.account_id INTO v_account;

    IF v_account IS NULL THEN
        RETURN NULL;
    END IF;

    UPDATE public.auth_accounts SET password_hash = p_new_password_hash WHERE id = v_account;

    UPDATE public.auth_account_tokens
    SET superseded_at = p_now
    WHERE account_id = v_account AND used_at IS NULL AND superseded_at IS NULL;

    UPDATE public.auth_sessions
    SET revoked_at = p_now, revoked_reason = 'password_reset'
    WHERE account_id = v_account AND revoked_at IS NULL;

    RETURN v_account;
END;
$$;

-- 5.9 Lectura de una cuenta por id SIN su credencial (para respuestas de sesión).
CREATE FUNCTION auth_get_account_summary(p_account_id UUID)
RETURNS TABLE (account_id UUID, email VARCHAR(255), email_verified_at TIMESTAMPTZ, status VARCHAR(20))
LANGUAGE sql
STABLE
SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
    SELECT a.id, a.email_normalized, a.email_verified_at, a.status
    FROM public.auth_accounts a
    WHERE a.id = p_account_id;
$$;

-- ---------------------------------------------------------------------
-- 6. Propiedad y permisos
-- ---------------------------------------------------------------------
ALTER TABLE auth_sessions OWNER TO akryonix_owner;
ALTER TABLE auth_refresh_tokens OWNER TO akryonix_owner;
ALTER TABLE auth_account_tokens OWNER TO akryonix_owner;
ALTER FUNCTION auth_sessions_forbid_unrevoke() OWNER TO akryonix_owner;
ALTER FUNCTION auth_create_session(UUID, TEXT, TIMESTAMPTZ, TIMESTAMPTZ, UUID) OWNER TO akryonix_owner;
ALTER FUNCTION auth_get_session(UUID, UUID, TIMESTAMPTZ) OWNER TO akryonix_owner;
ALTER FUNCTION auth_rotate_refresh_token(TEXT, TEXT, TIMESTAMPTZ) OWNER TO akryonix_owner;
ALTER FUNCTION auth_select_tenant(UUID, UUID, UUID, TIMESTAMPTZ) OWNER TO akryonix_owner;
ALTER FUNCTION auth_revoke_session(UUID, UUID, TIMESTAMPTZ) OWNER TO akryonix_owner;
ALTER FUNCTION auth_issue_account_token(UUID, TEXT, TEXT, TIMESTAMPTZ, TIMESTAMPTZ, INTEGER) OWNER TO akryonix_owner;
ALTER FUNCTION auth_verify_email(TEXT, TIMESTAMPTZ) OWNER TO akryonix_owner;
ALTER FUNCTION auth_reset_password(TEXT, TEXT, TIMESTAMPTZ) OWNER TO akryonix_owner;
ALTER FUNCTION auth_get_account_summary(UUID) OWNER TO akryonix_owner;

REVOKE EXECUTE ON FUNCTION auth_sessions_forbid_unrevoke() FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION auth_create_session(UUID, TEXT, TIMESTAMPTZ, TIMESTAMPTZ, UUID) FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION auth_get_session(UUID, UUID, TIMESTAMPTZ) FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION auth_rotate_refresh_token(TEXT, TEXT, TIMESTAMPTZ) FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION auth_select_tenant(UUID, UUID, UUID, TIMESTAMPTZ) FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION auth_revoke_session(UUID, UUID, TIMESTAMPTZ) FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION auth_issue_account_token(UUID, TEXT, TEXT, TIMESTAMPTZ, TIMESTAMPTZ, INTEGER) FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION auth_verify_email(TEXT, TIMESTAMPTZ) FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION auth_reset_password(TEXT, TEXT, TIMESTAMPTZ) FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION auth_get_account_summary(UUID) FROM PUBLIC;

GRANT EXECUTE ON FUNCTION auth_create_session(UUID, TEXT, TIMESTAMPTZ, TIMESTAMPTZ, UUID) TO akryonix_app;
GRANT EXECUTE ON FUNCTION auth_get_session(UUID, UUID, TIMESTAMPTZ) TO akryonix_app;
GRANT EXECUTE ON FUNCTION auth_rotate_refresh_token(TEXT, TEXT, TIMESTAMPTZ) TO akryonix_app;
GRANT EXECUTE ON FUNCTION auth_select_tenant(UUID, UUID, UUID, TIMESTAMPTZ) TO akryonix_app;
GRANT EXECUTE ON FUNCTION auth_revoke_session(UUID, UUID, TIMESTAMPTZ) TO akryonix_app;
GRANT EXECUTE ON FUNCTION auth_issue_account_token(UUID, TEXT, TEXT, TIMESTAMPTZ, TIMESTAMPTZ, INTEGER) TO akryonix_app;
GRANT EXECUTE ON FUNCTION auth_verify_email(TEXT, TIMESTAMPTZ) TO akryonix_app;
GRANT EXECUTE ON FUNCTION auth_reset_password(TEXT, TEXT, TIMESTAMPTZ) TO akryonix_app;
GRANT EXECUTE ON FUNCTION auth_get_account_summary(UUID) TO akryonix_app;

COMMIT;
