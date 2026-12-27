-- =====================================================================
-- Akryonix - Identidades de Google a nivel de cuenta (ACR-INT-B2.3)
-- Requisitos: migraciones 001 a 011 aplicadas. PostgreSQL 16+.
--
--  * auth_google_identities: identidad externa de Google (sub estable)
--    asociada a una cuenta global. Un sub pertenece a una sola cuenta y una
--    cuenta tiene como máximo una identidad de Google. La tabla heredada
--    user_identities no se toca ni se migra.
--  * auth_google_challenges: desafíos persistentes de un solo uso (5 min)
--    para inicio de sesión y para vinculación. Solo se guardan hashes del
--    identificador y del nonce. Los de vinculación quedan atados a cuenta y
--    sesión.
--  * Ambas tablas: RLS sin políticas y sin GRANT para la aplicación. Solo se
--    operan con funciones SECURITY DEFINER estrechas y atómicas.
--  * El inicio de sesión con Google toma el bloqueo de la cuenta y crea la
--    sesión con auth_create_session (la función sin cerco de credencial NO
--    recupera acceso para la aplicación: la revocación de 011 se conserva).
--  * La vinculación exige cuenta activa y verificada, versión de credencial
--    vigente (cerco de 011) y sesión vigente bajo el bloqueo de cuenta, por
--    lo que un restablecimiento de contraseña concurrente nunca puede
--    coexistir con una vinculación realizada con la credencial anterior.
--
-- Tablas y funciones se crean con el ejecutor administrativo y se transfieren
-- a akryonix_owner al final, como en 009 a 011. Una sola transacción.
-- =====================================================================

BEGIN;

CREATE TABLE auth_google_identities (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    account_id UUID NOT NULL REFERENCES auth_accounts (id) ON DELETE CASCADE,
    provider VARCHAR(20) NOT NULL DEFAULT 'google',
    subject VARCHAR(255) NOT NULL,
    linked_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT ck_auth_google_identities_provider CHECK (provider = 'google'),
    CONSTRAINT ck_auth_google_identities_subject CHECK (length(subject) BETWEEN 1 AND 255 AND subject = btrim(subject)),
    CONSTRAINT uq_auth_google_identities_account UNIQUE (account_id),
    CONSTRAINT uq_auth_google_identities_subject UNIQUE (provider, subject)
);

CREATE TABLE auth_google_challenges (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    challenge_hash TEXT NOT NULL,
    nonce_hash TEXT NOT NULL,
    purpose VARCHAR(10) NOT NULL,
    account_id UUID REFERENCES auth_accounts (id) ON DELETE CASCADE,
    session_id UUID REFERENCES auth_sessions (id) ON DELETE CASCADE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    expires_at TIMESTAMPTZ NOT NULL,
    consumed_at TIMESTAMPTZ,
    CONSTRAINT uq_auth_google_challenges_hash UNIQUE (challenge_hash),
    CONSTRAINT ck_auth_google_challenges_hash CHECK (challenge_hash ~ '^[0-9a-f]{64}$'),
    CONSTRAINT ck_auth_google_challenges_nonce CHECK (nonce_hash ~ '^[0-9a-f]{64}$'),
    CONSTRAINT ck_auth_google_challenges_purpose CHECK (purpose IN ('login', 'link')),
    CONSTRAINT ck_auth_google_challenges_expiry CHECK (
        expires_at > created_at AND expires_at <= created_at + INTERVAL '5 minutes'),
    CONSTRAINT ck_auth_google_challenges_binding CHECK (
        (purpose = 'login' AND account_id IS NULL AND session_id IS NULL)
        OR (purpose = 'link' AND account_id IS NOT NULL AND session_id IS NOT NULL))
);

CREATE INDEX idx_auth_google_challenges_expires ON auth_google_challenges (expires_at);
CREATE INDEX idx_auth_google_challenges_session ON auth_google_challenges (session_id) WHERE session_id IS NOT NULL;

ALTER TABLE auth_google_identities ENABLE ROW LEVEL SECURITY;
ALTER TABLE auth_google_challenges ENABLE ROW LEVEL SECURITY;
REVOKE ALL ON auth_google_identities, auth_google_challenges FROM PUBLIC;

-- ---------------------------------------------------------------------
-- Desafío de inicio de sesión (anónimo, 5 minutos, un solo uso)
-- ---------------------------------------------------------------------
CREATE FUNCTION auth_google_create_login_challenge(
    p_challenge_hash TEXT, p_nonce_hash TEXT, p_now TIMESTAMPTZ, p_expires_at TIMESTAMPTZ
)
RETURNS VOID
LANGUAGE plpgsql SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
BEGIN
    IF p_challenge_hash IS NULL OR p_nonce_hash IS NULL OR p_now IS NULL OR p_expires_at IS NULL
       OR p_expires_at <= p_now OR p_expires_at > p_now + INTERVAL '5 minutes' THEN
        RAISE EXCEPTION 'Parámetros de desafío inválidos.' USING ERRCODE = '22023';
    END IF;

    -- Poda acotada de desafíos antiguos para que la tabla no crezca sin límite.
    DELETE FROM public.auth_google_challenges
    WHERE id IN (SELECT c.id FROM public.auth_google_challenges c
                 WHERE c.expires_at < p_now - INTERVAL '1 day' LIMIT 100);

    INSERT INTO public.auth_google_challenges (challenge_hash, nonce_hash, purpose, created_at, expires_at)
    VALUES (p_challenge_hash, p_nonce_hash, 'login', p_now, p_expires_at);
END;
$$;

-- ---------------------------------------------------------------------
-- Desafío de vinculación: atado a cuenta y sesión. Devuelve 'ok', 'session' o 'linked'.
-- ---------------------------------------------------------------------
CREATE FUNCTION auth_google_create_link_challenge(
    p_session_id UUID, p_account_id UUID, p_challenge_hash TEXT, p_nonce_hash TEXT,
    p_now TIMESTAMPTZ, p_expires_at TIMESTAMPTZ
)
RETURNS TEXT
LANGUAGE plpgsql SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
BEGIN
    IF p_session_id IS NULL OR p_account_id IS NULL OR p_challenge_hash IS NULL OR p_nonce_hash IS NULL
       OR p_now IS NULL OR p_expires_at IS NULL OR p_expires_at <= p_now
       OR p_expires_at > p_now + INTERVAL '5 minutes' THEN
        RAISE EXCEPTION 'Parámetros de desafío inválidos.' USING ERRCODE = '22023';
    END IF;

    PERFORM 1
    FROM public.auth_sessions s
    JOIN public.auth_accounts a ON a.id = s.account_id
    WHERE s.id = p_session_id AND s.account_id = p_account_id
      AND s.revoked_at IS NULL AND s.expires_at > p_now
      AND a.status = 'active' AND a.email_verified_at IS NOT NULL AND a.password_hash IS NOT NULL;
    IF NOT FOUND THEN
        RETURN 'session';
    END IF;

    IF EXISTS (SELECT 1 FROM public.auth_google_identities g WHERE g.account_id = p_account_id) THEN
        RETURN 'linked';
    END IF;

    DELETE FROM public.auth_google_challenges c
    WHERE c.session_id = p_session_id AND c.purpose = 'link' AND c.consumed_at IS NULL;

    INSERT INTO public.auth_google_challenges
        (challenge_hash, nonce_hash, purpose, account_id, session_id, created_at, expires_at)
    VALUES (p_challenge_hash, p_nonce_hash, 'link', p_account_id, p_session_id, p_now, p_expires_at);
    RETURN 'ok';
END;
$$;

-- ---------------------------------------------------------------------
-- Inicio de sesión con Google. status: 'ok' | 'challenge' | 'unlinked' | 'denied'.
-- Consume el desafío, resuelve la identidad por (proveedor, sub), bloquea la cuenta,
-- exige cuenta activa y verificada, y crea la sesión (negocio automático si hay
-- exactamente una membresía elegible). Nunca crea cuentas, negocios ni membresías.
-- ---------------------------------------------------------------------
CREATE FUNCTION auth_google_login(
    p_challenge_hash TEXT, p_nonce_hash TEXT, p_subject TEXT, p_now TIMESTAMPTZ,
    p_refresh_hash TEXT, p_expires_at TIMESTAMPTZ
)
RETURNS TABLE (status TEXT, account_id UUID, session_id UUID, selected_tenant_id UUID,
               selected_membership_id UUID, selection_version INTEGER)
LANGUAGE plpgsql SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
DECLARE
    v_challenge public.auth_google_challenges%ROWTYPE;
    v_account UUID;
    v_acc public.auth_accounts%ROWTYPE;
    v_tenants UUID[];
    v_tenant UUID;
    v_sid UUID;
    v_sel_tenant UUID;
    v_sel_membership UUID;
    v_sel_version INTEGER;
BEGIN
    IF p_challenge_hash IS NULL OR p_nonce_hash IS NULL OR p_subject IS NULL OR p_now IS NULL
       OR p_refresh_hash IS NULL OR p_expires_at IS NULL OR p_expires_at <= p_now THEN
        RAISE EXCEPTION 'Parámetros de inicio de sesión inválidos.' USING ERRCODE = '22023';
    END IF;

    SELECT * INTO v_challenge FROM public.auth_google_challenges c
    WHERE c.challenge_hash = p_challenge_hash AND c.purpose = 'login' FOR UPDATE;
    IF NOT FOUND OR v_challenge.consumed_at IS NOT NULL OR v_challenge.expires_at <= p_now THEN
        RETURN QUERY SELECT 'challenge'::TEXT, NULL::UUID, NULL::UUID, NULL::UUID, NULL::UUID, NULL::INTEGER;
        RETURN;
    END IF;

    -- El desafío se agota en el primer intento con un token de Google válido, acierte o no el nonce.
    UPDATE public.auth_google_challenges SET consumed_at = p_now WHERE id = v_challenge.id;
    IF v_challenge.nonce_hash <> p_nonce_hash THEN
        RETURN QUERY SELECT 'challenge'::TEXT, NULL::UUID, NULL::UUID, NULL::UUID, NULL::UUID, NULL::INTEGER;
        RETURN;
    END IF;

    SELECT g.account_id INTO v_account FROM public.auth_google_identities g
    WHERE g.provider = 'google' AND g.subject = p_subject;
    IF v_account IS NULL THEN
        RETURN QUERY SELECT 'unlinked'::TEXT, NULL::UUID, NULL::UUID, NULL::UUID, NULL::UUID, NULL::INTEGER;
        RETURN;
    END IF;

    SELECT * INTO v_acc FROM public.auth_accounts a WHERE a.id = v_account FOR UPDATE;
    IF NOT FOUND OR v_acc.status <> 'active' OR v_acc.email_verified_at IS NULL THEN
        RETURN QUERY SELECT 'denied'::TEXT, NULL::UUID, NULL::UUID, NULL::UUID, NULL::UUID, NULL::INTEGER;
        RETURN;
    END IF;

    SELECT array_agg(u.tenant_id) INTO v_tenants
    FROM public.users u JOIN public.tenants t ON t.id = u.tenant_id
    WHERE u.account_id = v_account AND u.is_active AND t.status = 'active';
    IF v_tenants IS NOT NULL AND cardinality(v_tenants) = 1 THEN
        v_tenant := v_tenants[1];
    END IF;

    SELECT s.session_id, s.selected_tenant_id, s.selected_membership_id, s.selection_version
    INTO v_sid, v_sel_tenant, v_sel_membership, v_sel_version
    FROM public.auth_create_session(v_account, p_refresh_hash, p_now, p_expires_at, v_tenant) s;
    IF v_sid IS NULL THEN
        RETURN QUERY SELECT 'denied'::TEXT, NULL::UUID, NULL::UUID, NULL::UUID, NULL::UUID, NULL::INTEGER;
        RETURN;
    END IF;

    RETURN QUERY SELECT 'ok'::TEXT, v_account, v_sid, v_sel_tenant, v_sel_membership, v_sel_version;
END;
$$;

-- ---------------------------------------------------------------------
-- Vinculación explícita. status: 'linked' | 'account' | 'credential' | 'session' |
-- 'challenge' | 'email' | 'conflict'. Bloquea primero la cuenta (como el restablecimiento
-- de contraseña) y luego la sesión; el desafío debe pertenecer a esa cuenta y sesión.
-- ---------------------------------------------------------------------
CREATE FUNCTION auth_google_link(
    p_challenge_hash TEXT, p_nonce_hash TEXT, p_session_id UUID, p_account_id UUID,
    p_credential_version BIGINT, p_subject TEXT, p_google_email TEXT, p_now TIMESTAMPTZ
)
RETURNS TEXT
LANGUAGE plpgsql SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
DECLARE
    v_acc public.auth_accounts%ROWTYPE;
    v_challenge public.auth_google_challenges%ROWTYPE;
BEGIN
    IF p_challenge_hash IS NULL OR p_nonce_hash IS NULL OR p_session_id IS NULL OR p_account_id IS NULL
       OR p_credential_version IS NULL OR p_subject IS NULL OR p_google_email IS NULL OR p_now IS NULL THEN
        RAISE EXCEPTION 'Parámetros de vinculación inválidos.' USING ERRCODE = '22023';
    END IF;

    SELECT * INTO v_acc FROM public.auth_accounts a WHERE a.id = p_account_id FOR UPDATE;
    IF NOT FOUND OR v_acc.status <> 'active' OR v_acc.email_verified_at IS NULL OR v_acc.password_hash IS NULL THEN
        RETURN 'account';
    END IF;
    IF v_acc.credential_version <> p_credential_version THEN
        RETURN 'credential';
    END IF;

    PERFORM 1 FROM public.auth_sessions s
    WHERE s.id = p_session_id AND s.account_id = p_account_id AND s.revoked_at IS NULL AND s.expires_at > p_now
    FOR SHARE;
    IF NOT FOUND THEN
        RETURN 'session';
    END IF;

    SELECT * INTO v_challenge FROM public.auth_google_challenges c
    WHERE c.challenge_hash = p_challenge_hash AND c.purpose = 'link'
      AND c.account_id = p_account_id AND c.session_id = p_session_id FOR UPDATE;
    IF NOT FOUND OR v_challenge.consumed_at IS NOT NULL OR v_challenge.expires_at <= p_now THEN
        RETURN 'challenge';
    END IF;

    UPDATE public.auth_google_challenges SET consumed_at = p_now WHERE id = v_challenge.id;
    IF v_challenge.nonce_hash <> p_nonce_hash THEN
        RETURN 'challenge';
    END IF;

    IF p_google_email <> v_acc.email_normalized THEN
        RETURN 'email';
    END IF;

    IF EXISTS (SELECT 1 FROM public.auth_google_identities g WHERE g.account_id = p_account_id) THEN
        RETURN 'conflict';
    END IF;

    BEGIN
        INSERT INTO public.auth_google_identities (account_id, provider, subject)
        VALUES (p_account_id, 'google', p_subject);
    EXCEPTION WHEN unique_violation THEN
        RETURN 'conflict';
    END;
    RETURN 'linked';
END;
$$;

ALTER TABLE auth_google_identities OWNER TO akryonix_owner;
ALTER TABLE auth_google_challenges OWNER TO akryonix_owner;
ALTER FUNCTION auth_google_create_login_challenge(TEXT, TEXT, TIMESTAMPTZ, TIMESTAMPTZ) OWNER TO akryonix_owner;
ALTER FUNCTION auth_google_create_link_challenge(UUID, UUID, TEXT, TEXT, TIMESTAMPTZ, TIMESTAMPTZ) OWNER TO akryonix_owner;
ALTER FUNCTION auth_google_login(TEXT, TEXT, TEXT, TIMESTAMPTZ, TEXT, TIMESTAMPTZ) OWNER TO akryonix_owner;
ALTER FUNCTION auth_google_link(TEXT, TEXT, UUID, UUID, BIGINT, TEXT, TEXT, TIMESTAMPTZ) OWNER TO akryonix_owner;

REVOKE EXECUTE ON FUNCTION auth_google_create_login_challenge(TEXT, TEXT, TIMESTAMPTZ, TIMESTAMPTZ) FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION auth_google_create_link_challenge(UUID, UUID, TEXT, TEXT, TIMESTAMPTZ, TIMESTAMPTZ) FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION auth_google_login(TEXT, TEXT, TEXT, TIMESTAMPTZ, TEXT, TIMESTAMPTZ) FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION auth_google_link(TEXT, TEXT, UUID, UUID, BIGINT, TEXT, TEXT, TIMESTAMPTZ) FROM PUBLIC;

GRANT EXECUTE ON FUNCTION auth_google_create_login_challenge(TEXT, TEXT, TIMESTAMPTZ, TIMESTAMPTZ) TO akryonix_app;
GRANT EXECUTE ON FUNCTION auth_google_create_link_challenge(UUID, UUID, TEXT, TEXT, TIMESTAMPTZ, TIMESTAMPTZ) TO akryonix_app;
GRANT EXECUTE ON FUNCTION auth_google_login(TEXT, TEXT, TEXT, TIMESTAMPTZ, TEXT, TIMESTAMPTZ) TO akryonix_app;
GRANT EXECUTE ON FUNCTION auth_google_link(TEXT, TEXT, UUID, UUID, BIGINT, TEXT, TEXT, TIMESTAMPTZ) TO akryonix_app;

COMMIT;
