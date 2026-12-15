#!/bin/bash
# Inicializa la base local de Akryonix la primera vez que se crea el contenedor.
# SOLO PARA DESARROLLO.
#
# 1. Aplica las migraciones y los seeds en orden.
# 2. Crea el usuario de la aplicación (akryonix_api), miembro de akryonix_app.
#    Nunca se le otorga akryonix_owner: eso desactivaría el RLS (ver database/README.md).
set -euo pipefail

DB_DIR=/akryonix/database

run_sql() {
    echo "==> Aplicando $1"
    psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" -f "$DB_DIR/$1"
}

run_sql migrations/001_initial_schema.sql
run_sql migrations/002_bot_phase.sql
run_sql migrations/003_telegram_channel.sql
run_sql seeds/001_initial_seed.sql
run_sql seeds/002_dev_bot_configs_seed.sql
run_sql seeds/003_dev_sandbox_ventas_seed.sql

echo "==> Creando el usuario de la aplicación akryonix_api"
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" \
     -v api_password="$AKRYONIX_API_PASSWORD" <<'SQL'
CREATE ROLE akryonix_api LOGIN PASSWORD :'api_password' IN ROLE akryonix_app;
SQL

echo "==> Base local de Akryonix lista"
