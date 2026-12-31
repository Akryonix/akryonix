#!/usr/bin/env bash
# Actualiza una base piloto inicializada desde el esquema 003 hasta 013.
set -euo pipefail

: "${PGHOST:?Falta PGHOST}"
: "${PGUSER:?Falta PGUSER}"
: "${PGDATABASE:?Falta PGDATABASE}"
[[ "$PGDATABASE" =~ ^[a-zA-Z_][a-zA-Z0-9_]*$ ]] || { echo 'Nombre de base no admitido.' >&2; exit 1; }
export PGCONNECT_TIMEOUT="${PGCONNECT_TIMEOUT:-10}"
export LC_ALL=C

script_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
migrations="$script_dir/../../database/migrations"
files=(
    001_initial_schema.sql 002_bot_phase.sql 003_telegram_channel.sql
    004_telegram_update_id.sql 005_telegram_inbound_processing.sql
    006_telegram_outbound_deliveries.sql 007_restricted_job_claim.sql
    008_user_and_catalog_alignment.sql 009_authentication_foundation.sql
    010_authentication_sessions.sql 011_authentication_credential_fencing.sql
    012_google_account_identities.sql 013_orders_and_inventory.sql
)
# Versión final de la actualización. Solo el ensayo local acepta un valor menor (por ejemplo 12) para
# comprobar el avance 012 → 013 por separado; el valor debe ser un entero entre 3 y el total de migraciones.
target="${AKRYONIX_UPGRADE_TARGET:-${#files[@]}}"
[[ "$target" =~ ^[0-9]+$ ]] && (( target >= 3 && target <= ${#files[@]} )) ||
    { echo 'AKRYONIX_UPGRADE_TARGET no es válido.' >&2; exit 1; }

# Preparar todo el lote antes de conectarse. No incluye credenciales.
batch=$(mktemp)
trap 'rm -f -- "$batch"' EXIT
{
    cat <<'SQL'
\set VERBOSITY terse
SET LOCAL search_path = public, pg_catalog;
SET LOCAL lock_timeout = '10s';
SET LOCAL statement_timeout = '15min';
DO $upgrade$
BEGIN
    IF current_setting('server_version_num')::integer < 160000 THEN
        RAISE EXCEPTION 'Se requiere PostgreSQL 16 o superior.';
    END IF;
    IF NOT pg_try_advisory_xact_lock(75218431, 12) THEN
        RAISE EXCEPTION 'Ya hay otra actualización de Akryonix en ejecución.';
    END IF;
    IF NOT EXISTS (SELECT FROM pg_class
        WHERE oid = to_regclass('public.akryonix_applied_sql') AND relkind = 'r' AND NOT relrowsecurity) THEN
        RAISE EXCEPTION 'Falta el ledger original o la tabla no es válida. Se requiere revisión manual.';
    END IF;
END
$upgrade$;
LOCK TABLE public.akryonix_applied_sql IN ACCESS EXCLUSIVE MODE;
CREATE TEMP TABLE upgrade_expected (version integer PRIMARY KEY, file_name text NOT NULL UNIQUE) ON COMMIT DROP;
SQL
    for i in "${!files[@]}"; do
        [[ -r "$migrations/${files[i]}" ]] || { echo "Falta la migración ${files[i]}." >&2; exit 1; }
        printf "INSERT INTO pg_temp.upgrade_expected VALUES (%d, 'migrations/%s');\n" "$((i+1))" "${files[i]}"
    done
    cat "$script_dir/upgrade-check.sql"
    for i in "${!files[@]}"; do
        (( i >= 3 && i < target )) || continue
        file="${files[i]}"
        printf '%s\n' "SELECT EXISTS (SELECT FROM public.akryonix_applied_sql WHERE file_name = 'migrations/$file') AS applied \\gset"
        printf '\\if :applied\n\\echo Ya aplicada: %s\n\\else\n\\echo Preparando: %s\n' "$file" "$file"
        # El lote sustituye el envoltorio de cada migración por la transacción de psql.
        awk '
            { sub(/\r$/, "") }
            /^BEGIN;[[:space:]]*$/ { if (++opens != 1 || closes) exit 1; next }
            /^COMMIT;[[:space:]]*$/ { if (++closes != 1 || !opens) exit 1; next }
            /^[[:space:]]*($|--)/ { print; next }
            !opens || closes || /^[[:space:]]*\\/ { exit 1 }
            { print }
            END { if (opens != 1 || closes != 1) exit 1 }
        ' "$migrations/$file" || { echo "Envoltorio inesperado en $file." >&2; exit 1; }
        printf "RESET ROLE;\nINSERT INTO public.akryonix_applied_sql (file_name) VALUES ('migrations/%s');\n" "$file"
        printf '\\endif\n'
    done
    cat "$script_dir/upgrade-check.sql"
    sed "s/TARGET_COUNT/$target/" <<'SQL'
DO $upgrade$
BEGIN
    IF (SELECT count(*) FROM public.akryonix_applied_sql WHERE file_name LIKE 'migrations/%') <> TARGET_COUNT THEN
        RAISE EXCEPTION 'La actualización no alcanzó la versión final esperada.';
    END IF;
END
$upgrade$;
SQL
} > "$batch"

psql -X -w -q --single-transaction --set=ON_ERROR_STOP=1 --file="$batch"
printf 'Actualización hasta %03d confirmada.\n' "$target"
