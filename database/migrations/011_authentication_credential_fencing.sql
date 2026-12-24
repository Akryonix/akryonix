BEGIN;

ALTER TABLE public.auth_accounts ADD COLUMN credential_version BIGINT NOT NULL DEFAULT 1;

CREATE FUNCTION public.auth_get_login_account(p_email TEXT)
RETURNS TABLE (account_id UUID, email VARCHAR(255), password_hash TEXT, email_verified_at TIMESTAMPTZ,
               status VARCHAR(20), credential_version BIGINT)
LANGUAGE sql STABLE SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
    SELECT l.account_id, l.email, l.password_hash, l.email_verified_at, l.status, a.credential_version
    FROM public.auth_get_account_by_email(p_email) l
    JOIN public.auth_accounts a ON a.id = l.account_id;
$$;

CREATE FUNCTION public.auth_create_verified_session(
    p_account_id UUID, p_credential_version BIGINT, p_refresh_hash TEXT,
    p_now TIMESTAMPTZ, p_expires_at TIMESTAMPTZ, p_tenant_id UUID
)
RETURNS TABLE (session_id UUID, selected_tenant_id UUID, selected_membership_id UUID, selection_version INTEGER)
LANGUAGE plpgsql SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
DECLARE
    v_version BIGINT;
BEGIN
    -- El bloqueo de cuenta se mantiene hasta que se confirma la sesión.
    SELECT a.credential_version INTO v_version
    FROM public.auth_accounts a
    WHERE a.id = p_account_id AND a.password_hash IS NOT NULL
    FOR UPDATE;

    IF NOT FOUND OR v_version IS DISTINCT FROM p_credential_version THEN
        RETURN;
    END IF;

    RETURN QUERY SELECT *
    FROM public.auth_create_session(p_account_id, p_refresh_hash, p_now, p_expires_at, p_tenant_id);
END;
$$;

ALTER FUNCTION public.auth_get_login_account(TEXT) OWNER TO akryonix_owner;
ALTER FUNCTION public.auth_create_verified_session(UUID, BIGINT, TEXT, TIMESTAMPTZ, TIMESTAMPTZ, UUID)
    OWNER TO akryonix_owner;

REVOKE EXECUTE ON FUNCTION public.auth_create_session(UUID, TEXT, TIMESTAMPTZ, TIMESTAMPTZ, UUID)
    FROM PUBLIC, akryonix_app;
REVOKE EXECUTE ON FUNCTION public.auth_get_login_account(TEXT) FROM PUBLIC;
REVOKE EXECUTE ON FUNCTION public.auth_create_verified_session(UUID, BIGINT, TEXT, TIMESTAMPTZ, TIMESTAMPTZ, UUID)
    FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.auth_get_login_account(TEXT) TO akryonix_app;
GRANT EXECUTE ON FUNCTION public.auth_create_verified_session(UUID, BIGINT, TEXT, TIMESTAMPTZ, TIMESTAMPTZ, UUID)
    TO akryonix_app;

-- Emisión, verificación y recuperación toman primero el bloqueo de cuenta y luego el de token.
CREATE OR REPLACE FUNCTION public.auth_verify_email(p_token_hash TEXT, p_now TIMESTAMPTZ)
RETURNS UUID
LANGUAGE plpgsql SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
DECLARE
    v_account UUID;
BEGIN
    SELECT a.id INTO v_account
    FROM public.auth_accounts a
    JOIN public.auth_account_tokens t ON t.account_id = a.id
    WHERE t.token_hash = p_token_hash AND t.purpose = 'verify_email' AND a.status = 'active'
    FOR UPDATE OF a;

    IF NOT FOUND THEN
        RETURN NULL;
    END IF;

    UPDATE public.auth_account_tokens t SET used_at = p_now
    WHERE t.account_id = v_account AND t.token_hash = p_token_hash AND t.purpose = 'verify_email'
      AND t.used_at IS NULL AND t.superseded_at IS NULL AND t.expires_at > p_now;

    IF NOT FOUND THEN
        RETURN NULL;
    END IF;

    UPDATE public.auth_accounts SET email_verified_at = COALESCE(email_verified_at, p_now)
    WHERE id = v_account;
    RETURN v_account;
END;
$$;

CREATE OR REPLACE FUNCTION public.auth_reset_password(p_token_hash TEXT, p_new_password_hash TEXT, p_now TIMESTAMPTZ)
RETURNS UUID
LANGUAGE plpgsql SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
DECLARE
    v_account UUID;
BEGIN
    IF p_new_password_hash IS NULL OR length(p_new_password_hash) NOT BETWEEN 1 AND 1024 THEN
        RAISE EXCEPTION 'Credencial inválida.' USING ERRCODE = '22023';
    END IF;

    SELECT a.id INTO v_account
    FROM public.auth_accounts a
    JOIN public.auth_account_tokens t ON t.account_id = a.id
    WHERE t.token_hash = p_token_hash AND t.purpose = 'reset_password' AND a.status = 'active'
    FOR UPDATE OF a;

    IF NOT FOUND THEN
        RETURN NULL;
    END IF;

    -- Se vuelve a comprobar el token después de adquirir el bloqueo de cuenta.
    UPDATE public.auth_account_tokens t SET used_at = p_now
    WHERE t.account_id = v_account AND t.token_hash = p_token_hash AND t.purpose = 'reset_password'
      AND t.used_at IS NULL AND t.superseded_at IS NULL AND t.expires_at > p_now;

    IF NOT FOUND THEN
        RETURN NULL;
    END IF;

    UPDATE public.auth_accounts
    SET password_hash = p_new_password_hash, credential_version = credential_version + 1
    WHERE id = v_account;

    UPDATE public.auth_account_tokens SET superseded_at = p_now
    WHERE account_id = v_account AND used_at IS NULL AND superseded_at IS NULL;

    UPDATE public.auth_sessions SET revoked_at = p_now, revoked_reason = 'password_reset'
    WHERE account_id = v_account AND revoked_at IS NULL;

    RETURN v_account;
END;
$$;

COMMIT;
