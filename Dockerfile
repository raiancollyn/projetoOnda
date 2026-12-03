FROM mcr.microsoft.com/dotnet/sdk:10.0.403 AS build
WORKDIR /src

COPY global.json Onda.csproj ./
RUN dotnet restore Onda.csproj

COPY . .
RUN dotnet publish Onda.csproj -c Release -o /out /p:UseAppHost=false --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0.14 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    Storage__DatabasePath=/data/onda.db \
    Storage__BackupIntervalHours=24 \
    Storage__BackupRetention=7 \
    DOTNET_EnableDiagnostics=0

# O healthcheck do Docker precisa de um cliente HTTP na imagem final.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /out ./
RUN mkdir -p /data && chown "$APP_UID:$APP_UID" /data
EXPOSE 8080

# The base image ships a non-root `app` user and exposes its UID.
USER $APP_UID

# O /health devolve 503 quando o SQLite não abre, então o Docker reinicia o
# contêiner em vez de deixá-lo "no ar" sem conseguir ler salas.
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --retries=3 \
    CMD curl -fsS http://127.0.0.1:8080/health || exit 1

ENTRYPOINT ["dotnet", "Onda.dll"]
