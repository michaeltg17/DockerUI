#!/bin/bash
# Checks the two pieces of shell logic the beta/release flow depends on, with the same
# inputs they will see in CI: reading the version out of the csproj, taking the next free
# beta number, copying a PR's `## Changes` section into release notes, and the Dockerfile's
# optional VERSION build arg. Run from anywhere: bash ci/selftest-release-shell.sh
set -uo pipefail

# The repository root, relative to this file - the csproj check must not depend on the
# caller's working directory (ci.sh runs it from the root, a person runs it from anywhere).
root=$(cd "$(dirname "$0")/.." && pwd)

fail=0

check() { # check <name> <expected> <actual>
  if [ "$2" = "$3" ]; then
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

# ---- the beta CI gate: only the `build` job's conclusion counts, and only success ----
# The workflow's two branches: no check-run at all -> refuse; any line that is not
# exactly "success" -> refuse. An in-progress job reaches the second branch as "pending"
# because the jq expression maps a null conclusion to that word.
gate() { # gate <conclusions, one per line>
  local out
  if [ -z "${1-}" ]; then echo refuse; return; fi
  if echo "$1" | grep -vqx success; then echo refuse; else echo allow; fi
}
check "gate: no CI run at all -> refuse" refuse "$(gate '')"
check "gate: still running -> refuse" refuse "$(gate 'pending')"
check "gate: failed -> refuse" refuse "$(gate 'failure')"
check "gate: success + a second failed build -> refuse" refuse "$(gate 'success
failure')"
check "gate: green -> allow" allow "$(gate 'success')"

# ---- the release version grep ----
check "release: version read from the csproj" "0.1.0" \
  "$(grep -oPm1 '(?<=<Version>)[^<]+' "$root/api/Api.csproj")"

# ---- the notes extraction: ## Changes up to the next level-2 heading ----
extract() { # body file on stdin
  printf '%s\n' "$(cat)" \
    | awk '/^##[[:space:]]*Changes/{f=1; next} /^## /{if (f) exit} f' \
    | sed '/./,$!d'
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

# ---- the ${VERSION:+...} form the Dockerfile uses ----
dockerfile_arg() { VERSION="$1"; echo "publish ${VERSION:+/p:Version=${VERSION}}"; }
check "dockerfile: empty VERSION passes no property" "publish " "$(dockerfile_arg '')"
check "dockerfile: a beta version is passed through" "publish /p:Version=0.1.0-beta.7" \
  "$(dockerfile_arg '0.1.0-beta.7')"

exit $fail
