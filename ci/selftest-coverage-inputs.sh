#!/bin/bash
# The coverage audit at the end of ci.sh's collection block: does a missing report read as a
# failed measurement, and does the message say what is missing? Nothing in the e2e suite can
# reach this - the audit runs after the suite, over the files the suite left. The run it is
# meant to catch was green at every step: no browser dump had been written, so the UI was
# scored as uncovered, and the quality gate failed on a coverage number nobody had measured.
# The block is taken out of ci.sh by its own two marker comments, so this tests the text CI
# runs rather than a copy of it. It is then run under the shell options ci.sh sets, which is
# the other half of testing that text: the audit ended a real run with exit 1 and no output
# at all because pipefail turns a no-match 'grep -l' into a failed pipeline and 'set -e'
# turns that into the end of the script, and this harness did not see it while it ran the
# block without -e. Run from anywhere: bash ci/selftest-coverage-inputs.sh
set -uo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
block=$(mktemp)

awk '
  /^# --- coverage inputs \(begin\) ---$/ { inside = 1 }
  inside { print }
  /^# --- coverage inputs \(end\) ---$/ { exit }
' "${root}/ci.sh" >"${block}"

if [[ ! -s "${block}" ]]; then
  echo "FAIL could not extract the coverage audit from ci.sh - did its marker comments change?" >&2
  exit 1
fi
echo "extracted $(wc -l <"${block}") lines from ci.sh"

# Read, never restate: an option list copied here is one that drifts from the script it
# claims to test, and that gap is exactly what this case now catches.
shell_opts=$(sed -n 's/^set -\([^ ]*\) \(.*\)$/\1 \2/p' "${root}/ci.sh" | head -1)
if [[ -z "${shell_opts}" ]]; then
  echo "FAIL could not read the shell options from ci.sh - did its 'set -…' line change?" >&2
  exit 1
fi
echo "the audit runs under: set -${shell_opts}"

fail=0

# What the suite leaves behind, written as the collector and the browser session write it:
# one Cobertura file per scenario dashboard under e2e/coverage/api, one dump per browser
# session under e2e/coverage/<scenario>, and the converted ui.lcov.
collected_report() { # collected_report <scenario> <class filename as the rewrite left it>
  mkdir -p "e2e/coverage/api"
  printf '<coverage><package><class filename="%s"><lines><line number="1" hits="3"/></line></class></package></coverage>\n' \
    "$2" > "e2e/coverage/api/${1}-session-1.cobertura.xml"
}

browser_dump() { # browser_dump <scenario> <the result array of the dump>
  mkdir -p "e2e/coverage/${1}"
  printf '{"result":%s}\n' "$2" > "e2e/coverage/${1}/context-1.v8.json"
}

browser_failure_note() { # browser_failure_note <scenario> <what the session recorded>
  mkdir -p "e2e/coverage/${1}"
  printf '%s\n' "$2" > "e2e/coverage/${1}/coverage-error.txt"
}

converted_ui() { mkdir -p e2e/coverage; printf 'SF:ui/src/app/app-page.tsx\nDA:1,1\nend_of_record\n' > e2e/coverage/ui.lcov; }

# run_case <name> <expected coverage_missing> <fixture code> <expected text>...
# The fixture code runs in a fresh directory and builds the only thing the audit can see:
# the collector's reports under e2e/coverage/api, a session's dump under
# e2e/coverage/<scenario>, and the converted ui.lcov.
run_case() {
  local name="$1" expected_missing="$2" fixture="$3" out status measured ok expected
  shift 3

  out=$(
    {
      cd "$(mktemp -d)" || exit 9
      eval "${fixture}"
      set -${shell_opts}
      source "${block}"
      echo "AUDIT_FLAG=${coverage_missing}"
    } 2>&1
  )
  status=$?
  measured=$(sed -n 's/^AUDIT_FLAG=//p' <<<"${out}" | tail -1)

  printf '%s: exit=%s coverage_missing=%s\n' "${name}" "${status}" "${measured}"
  printf '%s\n' "${out}" | grep -v '^AUDIT_FLAG=' | sed 's/^/       /'

  ok=1
  [[ "${measured}" == "${expected_missing}" ]] || ok=0
  for expected in "$@"; do
    [[ "${out}" == *"${expected}"* ]] || ok=0
  done

  if [[ "${ok}" -eq 1 ]]; then
    echo "ok   ${name}"
  else
    echo "FAIL ${name}: expected coverage_missing=${expected_missing} and each of:"
    for expected in "$@"; do echo "         - ${expected}"; done
    fail=1
  fi
}

# 1. Both reports are here: the counts are printed and nothing is claimed missing.
run_case "both reports present -> the run may report a number" 0 \
  "collected_report basic 'api/Features/Apps/AppService.cs'; browser_dump basic '[{\"url\":\"index.js\",\"functions\":[]}]'; converted_ui" \
  "Coverage inputs: C# session reports=1 with unresolved paths=0 browser dumps=1 ui.lcov=present" \
  "AUDIT_FLAG=0"

# 2. The run that was green and wrong: the C# half is there, no browser dump at all.
run_case "no browser dump -> fails and names what that leaves unmeasured" 1 \
  "collected_report basic 'api/Features/Apps/AppService.cs'" \
  "no browser coverage dump (.v8.json) was written, so every ui/src file is measured as uncovered" \
  "Coverage: incomplete"

# 3. The same, and the suite left the reason beside the dumps it did not write: the audit
# repeats it, because the suite's own warning went into one test's output and nobody printed it.
run_case "no browser dump with a recorded reason -> the reason reaches the log" 1 \
  "collected_report basic 'api/Features/Apps/AppService.cs'; browser_failure_note basic \"NotSupportedException: the page object carries no '_connection'\"" \
  "NotSupportedException: the page object carries no '_connection'" \
  "no browser coverage dump (.v8.json) was written"

# 4. The other half missing: dashboards that ran with no collector in front of them.
run_case "no C# session report -> fails and names the collector" 1 \
  "browser_dump basic '[{\"url\":\"index.js\"}]'; converted_ui" \
  "no C# coverage session report was collected"

# 5. Reports are present and still name the e2e image's build dir: the Cobertura importer
# resolves real paths, so it would match none of them - the failure this rewrite exists to
# prevent, and the one a changed rewrite pattern would quietly bring back.
run_case "a report still naming /src/api -> fails and names the importer" 1 \
  "collected_report basic '/src/api/Features/Apps/AppService.cs'; browser_dump basic '[{\"url\":\"index.js\"}]'; converted_ui" \
  "1 collected report(s) still name /src/api/ paths" \
  "with unresolved paths=1"

# 6. The browser half ran and the converter mapped nothing: an absent report is not a zero.
run_case "dumps without an lcov -> says the conversion produced nothing" 1 \
  "collected_report basic 'api/Features/Apps/AppService.cs'; browser_dump basic '[]'" \
  "1 browser dump(s) were written but the conversion produced no ui.lcov"

rm -f "${block}"
exit "${fail}"
