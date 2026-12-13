# API de configuraciÃ³n de BotIA

API ASP.NET Core para que el panel y el sandbox configuren bots y productos. La API no
contiene reglas de negocio: valida con Core y persiste con Infrastructure, siempre dentro de
una `TenantTransaction` con RLS.

## ConfiguraciÃ³n local

Levanta PostgreSQL desde la raÃ­z del repositorio:

```powershell
docker compose -f infra/docker-compose.yml up -d
```

Guarda la conexiÃ³n del usuario de aplicaciÃ³n y una API key de desarrollo en user-secrets:

```powershell
dotnet user-secrets set --project bot-ia/Api "ConnectionStrings:Akryonix" "Host=localhost;Port=5433;Database=akryonix;Username=akryonix_api;Password=akryonix_api_dev"
dotnet user-secrets set --project bot-ia/Api "Api:ApiKey" "local-development-key"
dotnet user-secrets set --project bot-ia/Api "Gemini:ApiKey" "tu-api-key-de-gemini"
```

La autenticaciÃ³n mediante `X-Api-Key` es provisional para el piloto. No reemplaza la futura
autenticaciÃ³n de usuarios del panel. Los valores tambiÃ©n pueden configurarse con las variables
`ConnectionStrings__Akryonix`, `Api__ApiKey` y `Gemini__ApiKey`; `appsettings.json` no contiene
secretos.

Inicia la API:

```powershell
dotnet run --project bot-ia/Api
```

El panel local `http://localhost:3000` estÃ¡ autorizado por CORS.

## Endpoints

Todas las rutas `/api` requieren el encabezado `X-Api-Key`.

| MÃ©todo | Ruta | Uso |
| --- | --- | --- |
| GET | `/api/tenants/{tenantId}/bots` | Lista bots del tenant. |
| GET | `/api/tenants/{tenantId}/bots/{botId}` | Obtiene un bot. |
| POST | `/api/tenants/{tenantId}/bots` | Crea un bot. |
| PUT | `/api/tenants/{tenantId}/bots/{botId}` | Actualiza un bot. |
| POST | `/api/tenants/{tenantId}/bots/{botId}/preview` | Genera una respuesta sin guardar conversaciÃ³n. |
| GET | `/api/tenants/{tenantId}/products` | Lista productos. |
| POST | `/api/tenants/{tenantId}/products` | Crea un producto. |
| PUT | `/api/tenants/{tenantId}/products/{productId}` | Actualiza un producto. |

`channel_id` es nullable: `null` identifica el bot por defecto del tenant. La base y el
repositorio impiden tener dos bots activos para el mismo canal o dos bots por defecto activos.
Los campos `enabled_tools`, `business_hours` y `attributes` son objetos JSON. Los nombres del
contrato usan `snake_case`.

La vista previa usa Gemini por REST y no guarda conversaciones. Si el bot tiene `catalog`
habilitado, incluye sus productos activos en el contexto enviado al modelo.

## OpenAPI

El documento generado estÃ¡ disponible sin API key en:

```text
/openapi/v1.json
```

El panel puede usar ese documento para generar su cliente tipado.
