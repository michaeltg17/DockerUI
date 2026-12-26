#!/bin/sh
# Coverage-collector entrypoint for the e2e image (the 'e2e-runtime' target of the root
# Dockerfile): runs the dashboard under dotnet-coverage so the API is traced, and flushes a
# Cobertura report to the mounted /app/coverage sink when the container stops.
#
# COVERAGE_OUTPUT names the sink file under /app/coverage (default: the single
# coverage.cobertura.xml). The e2e fixture passes a per-class-fixture value
# (session-N/coverage.cobertura.xml): test classes recycle their scenario's
# dashboard container (compose down after each class flushes one collector
# session), so every session must land in its own file or the last container
# would overwrite every earlier session's hits. The subdirectory is created
# here, inside the container, so it is owned by the dashboard's uid and stays
# writable regardless of who owns the host mount.
set -eu

output="/app/coverage/${COVERAGE_OUTPUT:-coverage.cobertura.xml}"
mkdir -p "$(dirname "${output}")"

# A scenario also restarts its dashboard mid-suite (ScenarioEnvironment.RestartDashboardAsync
# - a 'docker compose restart', used by the credential-rotation tests): that ends this collector
# run and starts a new one in the same container with the same COVERAGE_OUTPUT. Stamp each
# collector run's file so the restarted session's flush never overwrites the session that ran
# before the restart.
output="${output%.cobertura.xml}.$(date +%s)-$$.cobertura.xml"

# exec keeps the collector as PID 1, so compose's SIGTERM reaches it directly.
# The session id is stamped per run like the file: a container that restarts
# reuses its /tmp, and dotnet-coverage then treats a repeated session id as an
# existing session - the restarted run would trace nothing.
#
# "$@" forwards the command's arguments, because the release image's entrypoint is
# 'ENTRYPOINT ["dotnet", "DockerUI.Api.dll"]' and the arguments after it are the app's own
# verbs ('--hash-password', '--verify-password'). Without this the two images
# disagree about what 'docker run <image> --hash-password' does: the release image
# printed a hash, this one started the dashboard and ignored the argument
# (measured - the container came up with 'Authentication: open' and never exited).
# APP_TMPDIR is one scenario's knob (state-path): the dashboard must see an
# unwritable scratch directory while the collector keeps its own. The collector
# cannot share it - a container whose /tmp is not writable (a read-only root, or
# /tmp mounted :ro) never starts the app at all, with 'Provided session ID is
# invalid or already exists', measured with and without a --settings TempDirectory.
# And the environment cannot be set for the container either: dotnet-coverage
# hands its own environment to the child, and a TMPDIR in the container was still
# a writable scratch for the child (measured - the run that should have failed
# passed). So the only shape that reaches the app alone is a shell in front of it -
# and that shell has to *export* it: a bare 'TMPDIR="$1"; shift; exec …' assignment
# is a shell variable, not part of the environment, and the dashboard it execs never
# sees it (measured - /proc/<pid>/environ of the app has no TMPDIR that way).
if [ -n "${APP_TMPDIR:-}" ]; then
    exec /opt/dotnet-coverage/dotnet-coverage collect \
        --session-id "dockerui-e2e-$(date +%s)-$$" \
        --output-format cobertura \
        --output "${output}" \
        --nologo \
        -- /bin/sh -c 'export TMPDIR="$1"; shift; exec dotnet DockerUI.Api.dll "$@"' \
            sh "${APP_TMPDIR}" "$@"
fi

exec /opt/dotnet-coverage/dotnet-coverage collect \
    --session-id "dockerui-e2e-$(date +%s)-$$" \
    --output-format cobertura \
    --output "${output}" \
    --nologo \
    -- dotnet DockerUI.Api.dll "$@"
