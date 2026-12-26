# syntax=docker/dockerfile:1

# One Dockerfile, two image targets.
#
# - `runtime` is the LAST stage, so it is the default target: what a bare `docker build .`
#   (the product command in AGENTS.md and the root docker-compose.yml) builds, and what the
#   release and beta jobs push.
# - `e2e-runtime` is the image the e2e scenarios run, built by the suite with
#   `docker build --target e2e-runtime` (e2e/Environments/ScenarioEnvironment).
#
# The two differ in exactly two things, both there to feed SonarCloud the coverage the e2e
# scenarios actually exercise: the UI build emits source maps (vite --mode e2e), so browser
# V8 coverage can be remapped to ui/src, and the API runs under the dotnet-coverage
# collector, which writes a Cobertura report to the mounted /app/coverage volume when the
# container is stopped (compose down sends SIGTERM to the collector, which flushes and exits
# promptly). Everything else - the UI install, the API build, the runtime's curl and
# uid-1000 setup, EXPOSE and the healthcheck - is written once, in the shared stages, so the
# two images cannot drift apart the way the two files this replaced had started to.
#
# Neither target is passed a version: the e2e image is not shipped and a version on a test
# image would be a second number to keep honest. The beta workflow is the only caller that
# sets the VERSION arg, and it sets it for the shipped target.

# ---- Stage 1: install the UI dependencies (shared by both UI builds) --------------
FROM node:24-alpine AS ui-deps
WORKDIR /app
COPY ui/package.json ui/package-lock.json ./
# --ignore-scripts: the dependency tree is fixed by the lockfile, so no
# package lifecycle code runs during install (verified: vite/esbuild resolve
# their binaries through optionalDependencies).
RUN npm ci --no-audit --no-fund --ignore-scripts

# ---- Stage 2a: build the React UI for the image that ships ------------------------
FROM ui-deps AS ui-build
COPY ui/ ./
RUN npm run build

# ---- Stage 2b: build the React UI for the e2e image -------------------------------
FROM ui-deps AS ui-build-e2e
COPY ui/ ./
# --mode e2e: the only difference from the production build is the source maps
# (ui/vite.config.ts switches sourcemap on for that mode).
RUN npm run build -- --mode e2e

# ---- Stage 3: build the .NET API (one stage serves both images) -------------------
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS api-build
WORKDIR /src
# The product version baked into the assembly. Empty (the normal path: every release
# build, and the e2e target) means "whatever <Version> api/DockerUI.Api.csproj says" -
# that file is the only place the version is written. The beta workflow passes
# "<base>-beta.N" here so the image it publishes carries exactly the version of the
# tag it reserved, and a person testing a beta can tell which build they are looking
# at (.github/workflows/beta.yml).
ARG VERSION=
COPY .editorconfig ./
# The SDK pin. The SDK resolves global.json from the working directory upwards, never into the
# project folder, so the file has to be at the stage root - and that is why it lives at the
# repository root rather than under api/ (which is also where ci.sh runs the build from).
COPY global.json ./
# The compiler/analyzer stance is one file at the repository root (specs/dotnet.md §5), and MSBuild
# finds it by walking up from the project - so it lands at the stage root like .editorconfig and
# global.json do. The PackageVersion list stays in api/: it is this solution's dependency graph.
COPY Directory.Build.props ./
COPY api/Directory.Packages.props api/
COPY api/DockerUI.Api.csproj api/
RUN dotnet restore api/DockerUI.Api.csproj
COPY api/ ./api/
# ${VERSION:+...}: the property is passed only when the argument is non-empty, so an
# unqualified build (the release path, and every local `docker build`) takes the
# csproj value and no build ever overrides the release version with an empty string.
RUN dotnet publish api/DockerUI.Api.csproj -c Release -o /app/api /p:UseAppHost=false \
    ${VERSION:+/p:Version=${VERSION}}

# ---- Stage 4: the coverage-collector tool (only the e2e target uses it) -----------
# dotnet tool install needs the SDK image; the tool itself rolls forward onto the
# runtime's .NET (its runtimeconfig carries rollForward=Major).
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS coverage-tool
RUN dotnet tool install --tool-path /opt/dotnet-coverage dotnet-coverage --version 18.12.0

# ---- Stage 5: the part of the runtime both images share ---------------------------
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime-base
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production
# curl powers the HTTP healthcheck below; install it in its own layer (before the
# app COPYs) so code rebuilds do not repeat the package download.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
# Run as a dedicated non-root user with a fixed uid (1000 = the standard first-user
# uid on Linux hosts, so a host appsettings.json created by the normal user is owned
# correctly without a chown). The base image occupies uid/gid 1000 with its own
# 'ubuntu' account, which is dropped first (guarded for base images that do not ship
# it); dockerui is then created fresh, so it inherits no supplementary groups and the
# build does not depend on a user the base image happens to ship.
# /var/lib/dockerui is the directory a deployment points 'DockerUI:DataPath' at - where the
# session key ring and the app state live - and creating it here is load-bearing rather than
# tidy: a named volume mounted at a path the image never created comes up root-owned, so uid
# 1000 could write nothing into it, and a state directory that cannot be written fails the
# boot naming the path (the state-path scenario asserts that directory is the one the
# dashboard writes into). The daemon socket is granted no groups of its own: its owning group
# depends on the host (root:root on Docker Desktop, root:docker on Linux hosts), so the compose
# files pass that gid through group_add ("${SOCKET_GROUP_GID:-0}") instead of baking gids in.
# The app's own files are copied by the targets below, which is also where /app and the
# packaged appsettings.json are handed to the user - a chown needs root, so this stage
# stays root and every target ends with USER dockerui.
RUN if getent passwd 1000 >/dev/null; then userdel -r "$(getent passwd 1000 | cut -d: -f1)"; fi \
    && if getent group 1000 >/dev/null; then groupdel "$(getent group 1000 | cut -d: -f1)"; fi \
    && groupadd --gid 1000 dockerui \
    && useradd --uid 1000 --gid dockerui --create-home --shell /usr/sbin/nologin dockerui \
    && mkdir -p /var/lib/dockerui \
    && chown dockerui:dockerui /var/lib/dockerui
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=10s \
  CMD curl -fsS http://127.0.0.1:8080/health/live || exit 1

# ---- Stage 6: the image the e2e scenarios run (docker build --target e2e-runtime) -
FROM runtime-base AS e2e-runtime
ENV DOTNET_COVERAGE_NOLOGO=1 \
    DOTNET_COVERAGE_TELEMETRY_OPTOUT=1
# The pair of app COPYs is repeated in both runtime targets on purpose: the stage the UI
# output comes from is the only difference between the two images, and moving the COPYs into
# the shared stage would leave one image carrying the other one's wwwroot.
COPY --from=api-build /app/api ./
COPY --from=ui-build-e2e /app/dist ./wwwroot
COPY --from=coverage-tool /opt/dotnet-coverage /opt/dotnet-coverage
# The same ownership line as the shipped target - /app and the packaged appsettings.json,
# because a settings save copies its bytes over that file in place (a read-only settings
# *directory* stays a possible deployment; a bind-mounted appsettings.json must be owned by
# uid 1000 on the host) - plus /app/coverage, the Cobertura sink the scenario compose files
# bind-mount, created here so it exists even when a run skips the mount. The daemon socket
# is left to the compose files' group_add, as in every other scenario.
RUN mkdir -p /app/coverage \
    && chown dockerui:dockerui /app /app/appsettings.json /app/coverage
# The dashboard process runs under the coverage collector: SIGTERM from compose
# down reaches the collector (PID 1), which cancels the app, flushes the Cobertura
# report to /app/coverage and exits. COVERAGE_OUTPUT (set per scenario dashboard
# by the e2e fixture) names the sink file so each container's session lands in
# its own report: test classes recycle their scenario's container, and one shared
# file would keep only the last session's hits.
# Invoked through /bin/sh rather than an exec bit or COPY --chmod: the e2e
# fixture's build runs on whatever builder the runner has, and --chmod is a
# BuildKit-only directive (the legacy builder rejects the Dockerfile outright).
COPY e2e/coverage/collect.entrypoint.sh /opt/collect.entrypoint.sh
USER dockerui
ENTRYPOINT ["/bin/sh", "/opt/collect.entrypoint.sh"]

# ---- Stage 7: the image that ships - last, so it is the default target ------------
FROM runtime-base AS runtime
COPY --from=api-build /app/api ./
COPY --from=ui-build /app/dist ./wwwroot
# Only /app, the packaged appsettings.json and the state directory (created in the shared
# stage above) are handed to the user: a settings save writes its temporary file in the
# state directory and copies the bytes over the settings file in place (needs that file
# writable, not the directory holding it), so a read-only settings mount stays a possible
# deployment; a bind-mounted appsettings.json must be owned by uid 1000 on the host,
# everything else stays root-owned.
RUN chown dockerui:dockerui /app /app/appsettings.json
USER dockerui
ENTRYPOINT ["dotnet", "DockerUI.Api.dll"]
