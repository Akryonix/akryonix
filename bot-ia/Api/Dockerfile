# Imagen de la Api de configuración de BotIA (Railway).
# Se construye desde la raíz del repositorio: docker build -f bot-ia/Api/Dockerfile .
# Solo copia los proyectos que la Api necesita; global.json no se copia porque la imagen
# del SDK ya trae .NET 10.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# 1. Restaurar paquetes (se cachea mientras no cambien los .csproj).
COPY bot-ia/Core/Akryonix.BotIa.Core.csproj bot-ia/Core/
COPY bot-ia/Infrastructure/Akryonix.BotIa.Infrastructure.csproj bot-ia/Infrastructure/
COPY bot-ia/Api/Akryonix.BotIa.Api.csproj bot-ia/Api/
RUN dotnet restore bot-ia/Api/Akryonix.BotIa.Api.csproj

# 2. Compilar y publicar.
COPY bot-ia/Core/ bot-ia/Core/
COPY bot-ia/Infrastructure/ bot-ia/Infrastructure/
COPY bot-ia/Api/ bot-ia/Api/
RUN dotnet publish bot-ia/Api/Akryonix.BotIa.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .

ENV ASPNETCORE_ENVIRONMENT=Production
EXPOSE 8080

# Railway indica el puerto en la variable PORT; en local se usa 8080.
CMD ["sh", "-c", "ASPNETCORE_HTTP_PORTS=${PORT:-8080} exec dotnet Akryonix.BotIa.Api.dll"]
