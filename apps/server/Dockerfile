# Build context is the repository root.

# The two build stages run on the processor of the machine doing the build and
# produce output for the processor the image is for, so an arm64 image does not
# have to be compiled under emulation.

# 1. Admin UI. Its output is the same for every processor.
FROM --platform=$BUILDPLATFORM node:26-alpine AS web
WORKDIR /repo
COPY package.json package-lock.json tsconfig.base.json ./
COPY packages ./packages
COPY apps/web ./apps/web
COPY apps/site/package.json ./apps/site/package.json
RUN npm ci
RUN npm run build --workspace @pbi-ops/web

# 2. Server
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS server
ARG TARGETARCH
WORKDIR /repo
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src ./src
COPY apps/server ./apps/server
# The OpenAPI document is committed in packages/api-client and checked by CI. Generating it here
# would load the server built for the target processor, which fails when that is not this one.
RUN dotnet publish apps/server/PbiOps.Server.csproj -c Release -a $TARGETARCH -o /out -p:OpenApiGenerateDocuments=false

# 3. Runtime: one process serving the API and the admin UI
FROM mcr.microsoft.com/dotnet/aspnet:10.0
# The PostgreSQL driver probes for Kerberos support at start-up and logs an error without it.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=server /out ./
COPY --from=web /repo/apps/web/dist ./wwwroot
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "PbiOps.Server.dll"]
