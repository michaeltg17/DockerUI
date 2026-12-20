# syntax=docker/dockerfile:1

# ---- Stage 1: build the React UI -------------------------------------------------
FROM node:24-alpine AS ui-build
WORKDIR /app
COPY ui/package.json ui/package-lock.json ./
# --ignore-scripts: the dependency tree is fixed by the lockfile, so no
# package lifecycle code runs during install (verified: vite/esbuild resolve
# their binaries through optionalDependencies).
RUN npm ci --no-audit --no-fund --ignore-scripts
COPY ui/ ./
RUN npm run build

# ---- Stage 2: build the .NET API --------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS api-build
WORKDIR /src
# The product version baked into the assembly. Empty (the normal path: every release
# build) means "whatever <Version> api/Api.csproj says" - that file is the only place
# the version is written. The beta workflow passes "<base>-beta.N" here so the image it
# publishes carries exactly the version of the tag it reserved, and a person testing a
# beta can tell which build they are looking at (.github/workflows/beta.yml).
ARG VERSION=
COPY .editorconfig ./
# global.json must sit in the stage root (the SDK resolves it from the working
# directory upwards, never into the project folder).
COPY api/global.json ./
COPY api/Directory.Build.props api/Directory.Packages.props api/
COPY api/Api.csproj api/
RUN dotnet restore api/Api.csproj
COPY api/ ./api/
# ${VERSION:+...}: the property is passed only when the argument is non-empty, so an
# unqualified build (the release path, and every local `docker build`) takes the
# csproj value and no build ever overrides the release version with an empty string.
RUN dotnet publish api/Api.csproj -c Release -o /app/api /p:UseAppHost=false \
    ${VERSION:+/p:Version=${VERSION}}

# ---- Stage 3: runtime -------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production
# curl powers the HTTP healthcheck below; install it in its own layer (before the
# app COPYs) so code rebuilds do not repeat the package download.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
COPY --from=api-build /app/api ./
COPY --from=ui-build /app/dist ./wwwroot
# Run as a dedicated non-root user with a fixed uid (1000 = the standard first-user
# uid on Linux hosts, so a host appsettings.json created by the normal user is owned
# correctly without a chown). The base image occupies uid/gid 1000 with its own
# 'ubuntu' account, which is dropped first (guarded for base images that do not ship
# it); dockerui is then created fresh, so it inherits no supplementary groups and the
# build does not depend on a user the base image happens to ship.
# Only /app, the packaged appsettings.json and the state directory are handed to the user:
# a settings save writes its temporary file in the state directory and copies the bytes over
# the settings file in place (needs that file writable, not the directory holding it), so a
# read-only settings mount stays a possible deployment; a bind-mounted appsettings.json must
# be owned by uid 1000 on the host, everything else stays root-owned. The daemon socket is
# mounted read-only and its owning group depends on the host (root:root on Docker Desktop,
# root:docker on Linux hosts), so its gid is granted per deployment through the compose files'
# group_add ("${SOCKET_GROUP_GID:-0}") instead of baking gids into the image.
# /var/lib/dockerui is the directory a deployment points 'DockerUI:DataPath' at - where the
# session key ring and the app state live - and creating it here is load-bearing rather than
# tidy: a named volume mounted at a path the image never created comes up root-owned, so uid
# 1000 could write nothing into it, and a state directory that cannot be written fails the
# boot naming the path.
RUN if getent passwd 1000 >/dev/null; then userdel -r "$(getent passwd 1000 | cut -d: -f1)"; fi \
    && if getent group 1000 >/dev/null; then groupdel "$(getent group 1000 | cut -d: -f1)"; fi \
    && groupadd --gid 1000 dockerui \
    && useradd --uid 1000 --gid dockerui --create-home --shell /usr/sbin/nologin dockerui \
    && mkdir -p /var/lib/dockerui \
    && chown dockerui:dockerui /app /app/appsettings.json /var/lib/dockerui
USER dockerui
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=10s \
  CMD curl -fsS http://127.0.0.1:8080/health/live || exit 1
ENTRYPOINT ["dotnet", "Api.dll"]
