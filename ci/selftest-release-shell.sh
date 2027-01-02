#!/bin/bash
# The shell the release and beta flows are made of, checked against the inputs they will see
# in CI: read the version out of the csproj, take the next free beta number, refuse a commit
# whose checks are not green, copy a PR's `## Changes` section into release notes, and expand
# the Dockerfile's optional VERSION build arg. Run from anywhere: bash ci/selftest-release-shell.sh
set -uo pipefail

# The repository root, relative to this file - the csproj check must not depend on the
# caller's working directory (ci.sh runs it from the root, a person runs it from anywhere).
root=$(cd "$(dirname "$0")/.." && pwd)

# The check-run gate is two jq selections, so it needs jq (present on the ubuntu runner and in
# Dockerfile.ci). Missing here, say that - otherwise every gate case fails as a mystery.
if ! command -v jq >/dev/null; then
  echo "FAIL jq is required for the check-run gate cases" >&2
  exit 1
fi

fail=0

check() { # check <name> <expected> <actual>
  if [[ "$2" = "$3" ]]; then
    echo "ok   $1"
  else
    echo "FAIL $1"
    echo "       expected: [$2]"
    echo "       actual:   [$3]"
    fail=1
  fi
}

# ---- the beta number reserve: sed -n 's/^v$BASE-beta.N/…/p' | sort -n | tail -1 ----
BASE=0.1.0
next_from_tags() { # tags on stdin, exactly the pipeline in beta.yml
  N=$(sed -n "s/^v${BASE}-beta\.\([0-9]\+\).*/\1/p" | sort -n | tail -1)
  # 10# - a tag written v…-beta.09 must not be read as octal ($((09 + 1)) is a bash error).
  echo $(( 10#${N:-0} + 1 ))
}

check "reserve: no tags at all -> 1" 1 "$(printf '' | next_from_tags)"
check "reserve: only other versions ignored" 1 "$(printf 'v0.0.9\nv0.0.9-beta.4\nv0.0.9-beta.5\n' | next_from_tags)"
check "reserve: highest beta wins, not the last listed" 12 \
  "$(printf 'v0.1.0-beta.3\nv0.1.0-beta.11\nv0.1.0-beta.9\n' | next_from_tags)"
# A tag with a suffix (a hand-made v…-beta.2-rc) still occupies the number 2 — the next
# run must take 3, not reuse it and hit "reference already exists".
check "reserve: a tag with a suffix still counts" 3 \
  "$(printf 'v0.1.0-beta.1\nv0.1.0-beta.2-rc\n' | next_from_tags)"
check "reserve: 9 after 09 (numeric, not lexical, and not octal)" 10 \
  "$(printf 'v0.1.0-beta.09\n' | next_from_tags)"

# ---- the beta CI gate: the build job must have succeeded AND no check may be red ----
# Exactly the gate beta.yml applies: gh api --paginate emits one check-runs array per page,
# and jq -s 'add' merges those pages into one array before the two selections (a null
# conclusion is an in-progress job and maps to "pending"). The answer names WHY it refused,
# because the workflow's message has to be actionable.
gate() { # gate <concatenated check-runs page arrays>
  local checks build failed
  checks=$(jq -s 'add | [.[] | {name: .name, conclusion: (.conclusion // "pending")}]' <<<"$1")
  build=$(jq -r '[.[] | select(.name == "build") | .conclusion] as $b
    | if ($b | length) == 0 then ""
      elif ($b | all(. == "success")) then "success"
      else ($b | map(select(. != "success")) | first) end' <<<"$checks")
  failed=$(jq -r '[.[] | select(.conclusion == "failure") | .name] | unique | join(", ")' <<<"$checks")
  if [[ -z "$build" ]]; then echo "refuse:no-ci"; return; fi
  if [[ "$build" != "success" ]]; then echo "refuse:build=$build"; return; fi
  if [[ -n "$failed" ]]; then echo "refuse:failed=$failed"; return; fi
  echo allow
}

check "gate: no checks at all -> no CI yet" refuse:no-ci "$(gate '[]')"
check "gate: build still running" refuse:build=pending \
  "$(gate '[{"name":"build","conclusion":null}]')"
check "gate: build failed" refuse:build=failure "$(gate '[{"name":"build","conclusion":"failure"}]')"
check "gate: build green, nothing else red -> allow" allow \
  "$(gate '[{"name":"build","conclusion":"success"},{"name":"GitGuardian Security Checks","conclusion":"skipped"},{"name":"SonarCodeQuality","conclusion":"neutral"}]')"
check "gate: build green but a third-party check is red -> refuse, and name it" \
  "refuse:failed=GitGuardian Security Checks" \
  "$(gate '[{"name":"build","conclusion":"success"},{"name":"GitGuardian Security Checks","conclusion":"failure"}]')"
check "gate: two build runs (push + PR), one red -> refuse" refuse:build=failure \
  "$(gate '[{"name":"build","conclusion":"success"},{"name":"build","conclusion":"failure"}]')"
check "gate: two build runs, both green -> allow" allow \
  "$(gate '[{"name":"build","conclusion":"success"},{"name":"build","conclusion":"success"}]')"
check "gate: build appears on a later paginated page -> allow" allow \
  "$(gate '[{"name":"GitGuardian Security Checks","conclusion":"skipped"}] [{"name":"build","conclusion":"success"},{"name":"SonarCodeQuality","conclusion":"neutral"}]')"
check "gate: the two build checks are on different pages, one red -> refuse" refuse:build=failure \
  "$(gate '[{"name":"build","conclusion":"success"}] [{"name":"build","conclusion":"failure"}]')"
check "gate: a red check on the later page still refuses and names it" \
  "refuse:failed=GitGuardian Security Checks" \
  "$(gate '[{"name":"build","conclusion":"success"}] [{"name":"GitGuardian Security Checks","conclusion":"failure"}]')"

# ---- the release version grep ----
check "release: version read from the csproj" "0.1.0" \
  "$(grep -oPm1 '(?<=<Version>)[^<]+' "$root/api/DockerUI.Api.csproj")"

# ---- the notes extraction: ## Changes up to the next level-2 heading ----
# The awk program from .github/actions/release-notes, written once here so every case below
# reads the same one. The section is closed by clearing the flag, never by `exit`: `exit`
# also closes the pipe, and a writer that still has bytes to write then dies of EPIPE.
notes_awk='/^##[[:space:]]*Changes/ && !done {f=1; next}
           /^## / {if (f) {f=0; done=1}}
           f'
extract() { # body on stdin -> the notes it would produce
  printf '%s\n' "$(cat)" \
    | awk "$notes_awk" \
    | sed '/./,$!d'
}
extract_status() { # body on stdin -> only the pipeline's exit status, because a broken pipe is a status, not output
  printf '%s\n' "$(cat)" \
    | awk "$notes_awk" \
    | sed '/./,$!d' >/dev/null
}

body_with_changes=$(cat <<'EOF'
#296 splits what the app keeps into three buckets.

## Changes

- the credential is a file the deployment mounts read-only;
- `Auth:AdminPasswordHash` is gone and a file that still carries it fails the boot.

## Verification

- auth scenarios 15/15.
EOF
)
check "notes: only the Changes section is taken" \
  '- the credential is a file the deployment mounts read-only;
- `Auth:AdminPasswordHash` is gone and a file that still carries it fails the boot.' \
  "$(printf '%s\n' "$body_with_changes" | extract)"

body_heading_with_colon=$(cat <<'EOF'
## Changes:

- one bullet
EOF
)
check "notes: '## Changes:' still matches" "- one bullet" \
  "$(printf '%s\n' "$body_heading_with_colon" | extract)"

body_no_changes=$(cat <<'EOF'
## Why

- because
EOF
)
check "notes: no Changes section -> empty (the caller falls back to the body)" "" \
  "$(printf '%s\n' "$body_no_changes" | extract)"

body_level3=$(cat <<'EOF'
## Changes

- top level bullet

### Sub-heading inside Changes

- still part of Changes

## Docs

- not part of Changes
EOF
)
check "notes: a ### heading inside Changes does not end the section" \
  '- top level bullet

### Sub-heading inside Changes

- still part of Changes' \
  "$(printf '%s\n' "$body_level3" | extract)"

# A body longer than the pipe buffer (64 KiB on Linux) is what a long release PR really is,
# and it is the only input that can catch ending the section with `exit`: awk closed the
# read end while printf still had most of the body to write, and pipefail turned that into
# "printf: write error: Broken pipe", exit 1 - a beta that built and pushed its image and
# then failed before creating the release (seen for 0.1.0-beta.2, 2026-12-21, on a 55 KB
# description whose extraction was entirely correct). The notes alone pass either way, so
# what is asserted here is the exit status.
big_body='## Changes

- the first bullet survives the padding

## Verification

- not part of Changes
'
for pad in $(seq 1 4000); do
  big_body+="padding line ${pad} - long enough that the writer cannot finish before the reader stops
"
done
check "notes: a body over the pipe buffer still extracts only the Changes section" \
  '- the first bullet survives the padding' \
  "$(printf '%s\n' "$big_body" | extract)"
check "notes: ... and that pipeline exits 0 instead of dying of a broken pipe" 0 \
  "$(printf '%s\n' "$big_body" | extract_status; echo $?)"

# ---- the ${VERSION:+...} form the Dockerfile uses ----
dockerfile_arg() { VERSION="$1"; echo "publish ${VERSION:+/p:Version=${VERSION}}"; }
check "dockerfile: empty VERSION passes no property" "publish " "$(dockerfile_arg '')"
check "dockerfile: a beta version is passed through" "publish /p:Version=0.1.0-beta.7" \
  "$(dockerfile_arg '0.1.0-beta.7')"

exit $fail
