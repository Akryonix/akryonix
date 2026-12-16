# Imagen del Sandbox de Telegram (Railway). Es un proceso de consola que escucha Telegram
# con long polling: debe correr UNA sola instancia por token de bot.
# Se construye desde la raíz del repositorio: docker build -f bot-ia/Sandbox.Telegram/Dockerfile .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY bot-ia/Core/Akryonix.BotIa.Core.csproj bot-ia/Core/
COPY bot-ia/Infrastructure/Akryonix.BotIa.Infrastructure.csproj bot-ia/Infrastructure/
COPY bot-ia/Sandbox.Telegram/Akryonix.BotIa.Sandbox.Telegram.csproj bot-ia/Sandbox.Telegram/
RUN dotnet restore bot-ia/Sandbox.Telegram/Akryonix.BotIa.Sandbox.Telegram.csproj

COPY bot-ia/Core/ bot-ia/Core/
COPY bot-ia/Infrastructure/ bot-ia/Infrastructure/
COPY bot-ia/Sandbox.Telegram/ bot-ia/Sandbox.Telegram/
RUN dotnet publish bot-ia/Sandbox.Telegram/Akryonix.BotIa.Sandbox.Telegram.csproj -c Release -o /app --no-restore

# El Sandbox usa la referencia Microsoft.AspNetCore.App, por eso la imagen es aspnet.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .

ENV DOTNET_ENVIRONMENT=Production

CMD ["dotnet", "Akryonix.BotIa.Sandbox.Telegram.dll"]
