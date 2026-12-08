# Infraestructura local

Entorno de desarrollo con Docker: PostgreSQL 16 con `pgvector`, las migraciones y los seeds
aplicados, y el usuario de la aplicación creado.

> **Solo para desarrollo.** Las contraseñas por defecto son públicas a propósito; nunca se
> usan en un servidor.

## Requisitos

- Docker Desktop (Windows/macOS) o Docker Engine con Compose v2 (Linux).

## Levantar la base

Desde la raíz del repositorio:

```bash
docker compose -f infra/docker-compose.yml up -d
```

La primera vez, el contenedor:

1. Crea la base `akryonix` con las extensiones `pgcrypto` y `vector`.
2. Aplica `database/migrations/001` y `002`.
3. Aplica `database/seeds/001` (planes) y `002` (bots de desarrollo de Quito, Caracas y Santiago).
4. Crea el usuario de la aplicación `akryonix_api` (miembro de `akryonix_app`, sin acceso de dueño).

Para ver el avance o un error: `docker logs akryonix-postgres`.

## Conexión

| Dato | Valor |
| :--- | :--- |
| Host | `localhost` |
| Puerto | `5433` |
| Base | `akryonix` |
| Usuario de la aplicación | `akryonix_api` / `akryonix_api_dev` |
| Usuario administrador | `postgres` / `postgres_dev` (solo para migraciones y consultas manuales) |

Cadena de conexión para el backend (.NET):

```text
Host=localhost;Port=5433;Database=akryonix;Username=akryonix_api;Password=akryonix_api_dev
```

El backend **siempre** usa `akryonix_api`, nunca `postgres` ni `akryonix_owner`, para que se
aplique el aislamiento por tenant (RLS).

## Cambiar las contraseñas locales

Antes del primer `up`, define las variables de entorno:

```powershell
$env:AKRYONIX_DB_ADMIN_PASSWORD = "otra-clave"
$env:AKRYONIX_API_PASSWORD = "otra-clave"
```

## Reiniciar la base desde cero

Los scripts de inicio solo corren cuando la base está vacía. Para volver a aplicar todo
(por ejemplo, después de una migración nueva):

```bash
docker compose -f infra/docker-compose.yml down -v
docker compose -f infra/docker-compose.yml up -d
```

`down -v` borra todos los datos locales.
