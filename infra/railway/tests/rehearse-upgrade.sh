#!/usr/bin/env bash
# Ensayo en una base nueva y desechable, en un PostgreSQL local con el rol de aplicación existente.
set -euo pipefail

[[ "${PGHOST:-}" = 127.0.0.1 && -z "${PGHOSTADDR:-}" && -z "${PGSERVICE:-}" ]] ||
    { echo 'El ensayo solo admite PGHOST=127.0.0.1 y no admite servicios ni direcciones alternativas.' >&2; exit 1; }
here=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
migrations="$here/../../../database/migrations"
psql_args=(-X -w -q -v ON_ERROR_STOP=1)
db="akryonix_dep_a1_$(tr -d '-' < /proc/sys/kernel/random/uuid)"
log=$(mktemp)
created=false
cleanup() {
    local result=$?
    rm -f -- "$log"
    if "$created"; then
        dropdb -w --maintenance-db=postgres -- "$db" || result=1
    fi
    exit "$result"
}
trap cleanup EXIT

createdb -w --maintenance-db=postgres --template=template0 -- "$db"
created=true
export PGDATABASE="$db"
sql() { psql "${psql_args[@]}" "$@"; }
upgrade() { bash "$here/../upgrade-db.sh"; }
expect_failure() {
    if upgrade >"$log" 2>&1 || ! grep -Fq -- "$1" "$log"; then
        cat "$log" >&2
        echo "No se obtuvo el rechazo esperado: $1" >&2
        exit 1
    fi
    echo "Rechazo verificado: $1"
}

sql -c 'CREATE TABLE akryonix_applied_sql (file_name text PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now())'
for file in "$migrations"/00[1-3]_*.sql; do
    sql -f "$file"
    sql -c "INSERT INTO public.akryonix_applied_sql(file_name, applied_at)
        VALUES ('migrations/$(basename "$file")', '2026-01-01 UTC')"
done
sql -f "$here/fixture-003.sql"

# Esquema sin registro, registro sin esquema y contención durante una actualización.
sql -c 'ALTER TABLE public.webhook_events ADD COLUMN telegram_update_id bigint'
expect_failure 'discrepan en la migración 004'
sql -c 'ALTER TABLE public.webhook_events DROP COLUMN telegram_update_id'
sql -c "INSERT INTO public.akryonix_applied_sql(file_name) VALUES ('migrations/004_telegram_update_id.sql')"
expect_failure 'discrepan en la migración 004'
sql -c "DELETE FROM public.akryonix_applied_sql WHERE file_name = 'migrations/004_telegram_update_id.sql'"

coproc LOCK_HOLDER { sql -At; }
holder_pid=$LOCK_HOLDER_PID
printf '%s\n' 'BEGIN; SELECT pg_advisory_xact_lock(75218431, 12); SELECT true;' >&"${LOCK_HOLDER[1]}"
while IFS= read -r line <&"${LOCK_HOLDER[0]}"; do
    [[ "$line" == t ]] && break
done
[[ "${line:-}" == t ]]
expect_failure 'Ya hay otra actualización'
printf '%s\n' 'ROLLBACK;' '\q' >&"${LOCK_HOLDER[1]}"
wait "$holder_pid"

# Un fallo en 008 debe revertir también el DDL y los asientos de 004–007.
sql -c "UPDATE public.products SET attributes = '{\"item_type\":\"unsupported\"}' WHERE sku = 'legacy-service'"
expect_failure 'Existen productos con attributes.item_type no válido'
[[ "$(sql -Atc "SELECT count(*) FROM public.akryonix_applied_sql WHERE file_name LIKE 'migrations/%'")" == 3 ]]
[[ "$(sql -Atc "SELECT to_regclass('public.telegram_inbound_processing') IS NULL")" == t ]]
sql -c "UPDATE public.products SET attributes = '{\"item_type\":\"service\"}' WHERE sku = 'legacy-service'"

upgrade
sql -f "$here/verify-012.sql"
snapshot() {
    sql -Atc 'SELECT file_name, applied_at, xmin FROM public.akryonix_applied_sql ORDER BY file_name'
}
before=$(snapshot)
upgrade >"$log"
cat "$log"
[[ "$(grep -c '^Ya aplicada:' "$log")" == 9 && "$before" == "$(snapshot)" ]]
sql -c 'ALTER TABLE public.products DISABLE ROW LEVEL SECURITY'
expect_failure 'El RLS o los permisos'
sql -c 'ALTER TABLE public.products ENABLE ROW LEVEL SECURITY'
[[ "$before" == "$(snapshot)" ]]
echo 'Ensayo 003–012 correcto. La segunda ejecución conservó todas las entradas originales.'
