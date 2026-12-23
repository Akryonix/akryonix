-- =====================================================================
-- Akryonix - Reclamación restringida de jobs para el worker de Telegram
-- Requisitos: migraciones 001 a 006 aplicadas. PostgreSQL 16+.
--
-- Añade claim_next_job_restricted(): igual que claim_next_job (FOR UPDATE
-- SKIP LOCKED, solo jobs con intentos restantes, mismo orden) pero filtra
-- en PostgreSQL, antes de reclamar, por producto, tipos de job permitidos y
-- tenants piloto explícitos. Un job de otro tipo, tenant o producto nunca se
-- reclama ni se modifica.
--
-- No modifica claim_next_job ni ninguna migración anterior.
--
-- Seguridad: SECURITY DEFINER con search_path fijo (pg_catalog, public,
-- pg_temp), objetos calificados con esquema, parámetros validados y
-- EXECUTE solo para akryonix_app (revocado a PUBLIC). Solo admite los tipos
-- de job que tienen implementación real en el worker de Telegram.
--
-- La función se crea con el ejecutor administrativo y se transfiere al
-- dueño al final (ver 004 a 006).
-- =====================================================================

BEGIN;

CREATE FUNCTION claim_next_job_restricted(
    p_product_code TEXT,
    p_job_types TEXT[],
    p_tenant_ids UUID[]
)
RETURNS SETOF jobs
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = pg_catalog, public, pg_temp
AS $$
DECLARE
    claimed_job public.jobs%ROWTYPE;
    allowed_types CONSTANT TEXT[] := ARRAY[
        'process_webhook_event', 'process_inbound_message', 'send_outbound_message'];
BEGIN
    IF p_product_code IS NULL OR btrim(p_product_code) = '' THEN
        RAISE EXCEPTION 'El producto es obligatorio.' USING ERRCODE = '22023';
    END IF;

    IF p_job_types IS NULL
       OR pg_catalog.cardinality(p_job_types) NOT BETWEEN 1 AND 3
       OR pg_catalog.array_position(p_job_types, NULL) IS NOT NULL
       OR NOT (p_job_types <@ allowed_types) THEN
        RAISE EXCEPTION 'Tipos de job no válidos para la reclamación restringida.' USING ERRCODE = '22023';
    END IF;

    IF p_tenant_ids IS NULL
       OR pg_catalog.cardinality(p_tenant_ids) NOT BETWEEN 1 AND 50
       OR pg_catalog.array_position(p_tenant_ids, NULL) IS NOT NULL THEN
        RAISE EXCEPTION 'Tenants no válidos para la reclamación restringida.' USING ERRCODE = '22023';
    END IF;

    SELECT j.*
    INTO claimed_job
    FROM public.jobs j
    WHERE j.status = 'pending'
      AND j.available_at <= pg_catalog.now()
      AND j.attempts < j.max_attempts
      AND j.product_code = p_product_code
      AND j.job_type = ANY (p_job_types)
      AND j.tenant_id = ANY (p_tenant_ids)
    ORDER BY j.available_at ASC, j.created_at ASC
    FOR UPDATE SKIP LOCKED
    LIMIT 1;

    IF claimed_job.id IS NULL THEN
        RETURN;
    END IF;

    UPDATE public.jobs
    SET status = 'processing',
        locked_at = pg_catalog.now(),
        attempts = attempts + 1
    WHERE id = claimed_job.id
    RETURNING * INTO claimed_job;

    RETURN NEXT claimed_job;
END;
$$;

ALTER FUNCTION claim_next_job_restricted(TEXT, TEXT[], UUID[]) OWNER TO akryonix_owner;
REVOKE EXECUTE ON FUNCTION claim_next_job_restricted(TEXT, TEXT[], UUID[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION claim_next_job_restricted(TEXT, TEXT[], UUID[]) TO akryonix_app;

COMMIT;
