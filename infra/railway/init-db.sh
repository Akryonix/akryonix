#!/bin/bash
# Inicializa (o actualiza) la base de Akryonix en Railway.
# SOLO PARA EL ENTORNO DE PRUEBAS: aplica también los seeds de desarrollo.
#
# Se ejecuta desde tu computadora con Docker (ver infra/railway/README.md):
#   - Aplica, en orden, las migraciones y luego los seeds que todavía no se aplicaron.
#     Lleva el registro en la tabla akryonix_applied_sql, así se puede volver a correr
#     cuando llegue una migración nueva (004, 005…) sin repetir las anteriores.
#   - Crea el usuario de la aplicación akryonix_api (miembro de akryonix_app) si no existe.
#     Nunca se le otorga akryonix_owner: eso desactivaría el RLS (ver database/README.md).
#
# Variables obligatorias:
#   DATABASE_URL           URL pública de la base (postgresql://usuario:clave@host:puerto/base)
#   AKRYONIX_API_PASSWORD  contraseña que tendrá el usuario akryonix_api
set -euo pipefail

: "${DATABASE_URL:?Falta DATABASE_URL (URL pública de la base de Railway)}"
: "${AKRYONIX_API_PASSWORD:?Falta AKRYONIX_API_PASSWORD (contraseña para akryonix_api)}"

DB_DIR=/akryonix/database
PSQL=(psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -q)

echo "==> Conectando a la base"
"${PSQL[@]}" -c "CREATE TABLE IF NOT EXISTS akryonix_applied_sql (
    file_name TEXT PRIMARY KEY,
    applied_at TIMESTAMPTZ NOT NULL DEFAULT NOW());"

apply_folder() {
    local folder=$1
    for file in "$DB_DIR/$folder"/*.sql; do
        local name="$folder/$(basename "$file")"
        local applied
        applied=$("${PSQL[@]}" -tA -c "SELECT 1 FROM akryonix_applied_sql WHERE file_name = '$name'")
        if [[ "$applied" == "1" ]]; then
            echo "    ya aplicado: $name"
            continue
        fi
        echo "==> Aplicando $name"
        "${PSQL[@]}" -f "$file"
        "${PSQL[@]}" -c "INSERT INTO akryonix_applied_sql (file_name) VALUES ('$name');"
    done
}

apply_folder migrations
apply_folder seeds

echo "==> Usuario de la aplicación akryonix_api"
"${PSQL[@]}" -v api_password="$AKRYONIX_API_PASSWORD" <<'SQL'
SELECT format('CREATE ROLE akryonix_api LOGIN PASSWORD %L IN ROLE akryonix_app', :'api_password')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'akryonix_api')
\gexec
SELECT format('ALTER ROLE akryonix_api PASSWORD %L', :'api_password')
\gexec
SQL

echo "==> Base de Akryonix en Railway lista"
