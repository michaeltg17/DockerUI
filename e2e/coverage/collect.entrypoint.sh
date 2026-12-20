#!/bin/sh
# Coverage-collector entrypoint for the e2e image (Dockerfile.e2e): runs the
# dashboard under dotnet-coverage so the API is traced, and flushes a Cobertura
# report to the mounted /app/coverage sink when the container stops.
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

# The dashboard can also restart its own container mid-suite (its self-restart
# test): that ends this collector run and starts a new one in the same container
# with the same COVERAGE_OUTPUT. Stamp each collector run's file so the restarted
# session's flush never overwrites the session that ran before the restart.
output="${output%.cobertura.xml}.$(date +%s)-$$.cobertura.xml"

# exec keeps the collector as PID 1, so compose's SIGTERM reaches it directly.
# The session id is stamped per run like the file: a container that restarts
# reuses its /tmp, and dotnet-coverage then treats a repeated session id as an
# existing session - the restarted run would trace nothing.
#
# "$@" forwards the command's arguments, because the release image's entrypoint is
# 'ENTRYPOINT ["dotnet", "Api.dll"]' and the arguments after it are the app's own
# verbs ('--hash-password', '--verify-password'). Without this the two images
# disagree about what 'docker run <image> --hash-password' does: the release image
# printed a hash, this one started the dashboard and ignored the argument
# (measured - the container came up with 'Authentication: open' and never exited).
exec /opt/dotnet-coverage/dotnet-coverage collect \
    --session-id "dockerui-e2e-$(date +%s)-$$" \
    --output-format cobertura \
    --output "${output}" \
    --nologo \
    -- dotnet Api.dll "$@"
