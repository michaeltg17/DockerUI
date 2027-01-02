#!/bin/bash
# The upload half of ci.sh's SonarQube window, run against a stubbed scanner: does a rejected
# upload fail the run, and does the one rejection that is ours to fix say what to fix? The
# block is taken out of ci.sh by line range, so this tests the text CI runs rather than a
# copy of it. The rest of ci.sh is not runnable here (it needs docker, dotnet, lhci), which
# is why only the upload handling - the part with one branch and one decision - is extracted.
# Run from anywhere: bash ci/selftest-sonar-upload.sh
set -uo pipefail

# The repository root, relative to this file, so the extraction does not depend on the
# caller's working directory.
root=$(cd "$(dirname "$0")/.." && pwd)
block=$(mktemp)

# From the line that opens the upload log to the 'rm -f' that closes the upload handling.
# Anchored on those two lines because they are the block's own shape: the log exists only
# to be grepped, and the rm is the last thing done with it.
awk '
  /^  sonar_end_log="\$\(mktemp\)"$/ { inside = 1 }
  inside { print }
  inside && /^  rm -f "\$\{sonar_end_log\}"$/ { exit }
' "${root}/ci.sh" >"${block}"

if [[ ! -s "${block}" ]]; then
  echo "FAIL could not extract the upload block from ci.sh - did its opening or closing line change?" >&2
  exit 1
fi
echo "extracted $(wc -l <"${block}") lines from ci.sh"

fail=0

run_case() { # run_case <name> <scanner behaviour: refuse|other-failure|ok>
  local name="$1" behaviour="$2" status out
  # A shell function shadows an executable on PATH, so the block's `dotnet sonarscanner end`
  # call is answered here instead of running the scanner. The group's 2>&1 is collected
  # together: the block sends its own refusal to stderr, and the case is about both streams.
  out=$(
    {
      dotnet() {
        case "${behaviour}" in
          refuse) echo "ERROR: Automatic Analysis is enabled for this project; manual analysis is not allowed." ; return 1 ;;
          other-failure) echo "ERROR: Could not reach the analysis endpoint" ; return 1 ;;
          ok) echo "EXECUTION SUCCESS" ; return 0 ;;
        esac
      }
      SONAR_TOKEN="stub"
      source "${block}"
      echo "REACHED_THE_ANALYSIS_WAIT" # only a successful upload gets this far
    } 2>&1
  )
  status=$?
  printf '%s: exit=%s\n' "${name}" "${status}"
  printf '%s\n' "${out}" | sed 's/^/       /'

  case "${behaviour}" in
    refuse)
      # Fails, says which setting to change, and does not go on to wait for an analysis
      # that was never uploaded.
      if [[ "${status}" -eq 1 && "${out}" == *"Administration > Analysis Method"* && "${out}" != *"REACHED_THE_ANALYSIS_WAIT"* ]]; then
        echo "ok   ${name}"
      else
        echo "FAIL ${name}: expected exit 1 naming the setting, and no analysis wait"
        fail=1
      fi
      ;;
    other-failure)
      # Fails without blaming a setting that was not the problem.
      if [[ "${status}" -eq 1 && "${out}" != *"Administration > Analysis Method"* ]]; then
        echo "ok   ${name}"
      else
        echo "FAIL ${name}: expected exit 1 without the Automatic Analysis hint"
        fail=1
      fi
      ;;
    ok)
      if [[ "${status}" -eq 0 && "${out}" == *"REACHED_THE_ANALYSIS_WAIT"* ]]; then
        echo "ok   ${name}"
      else
        echo "FAIL ${name}: a successful upload must carry on to the analysis wait"
        fail=1
      fi
      ;;
  esac
}

run_case "refused because Automatic Analysis is on -> fails and names the setting" refuse
run_case "any other upload failure -> fails" other-failure
run_case "a successful upload -> carries on to the gate" ok

rm -f "${block}"
exit "${fail}"
