# syntax=docker/dockerfile:1

# ---- 1. React app ---------------------------------------------------------------------------------------------
FROM node:22-alpine AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

# ---- 2. ASP.NET Core API ----------------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS api
WORKDIR /src
COPY src/PropertySite.Api/PropertySite.Api.csproj src/PropertySite.Api/
RUN dotnet restore src/PropertySite.Api/PropertySite.Api.csproj
COPY src/PropertySite.Api/ src/PropertySite.Api/
RUN dotnet publish src/PropertySite.Api/PropertySite.Api.csproj -c Release -o /out --no-restore -p:UseAppHost=false
COPY --from=web /web/dist /out/wwwroot

# ---- 3. Runtime image -------------------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=api /out ./

# Everything that must survive a redeploy lives in /data: databases, listing images, the key ring, the feed archive, the mail outbox.
# No secrets and no sample feed are baked into the image; configuration comes from environment variables (see .env.example).
ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=8080 \
    Storage__DataPath=/data
RUN mkdir /data && chown $APP_UID:$APP_UID /data
VOLUME /data
USER $APP_UID
EXPOSE 8080

HEALTHCHECK --interval=30s --timeout=6s --start-period=45s --retries=3 CMD ["dotnet", "PropertySite.Api.dll", "healthcheck"]
# Extra commands are appended to the entrypoint, e.g. `docker compose run --rm --no-deps app hash-password "<password>"`.
ENTRYPOINT ["dotnet", "PropertySite.Api.dll"]
