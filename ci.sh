#!/usr/bin/env bash
set -euo pipefail

echo "========================================="
echo "  CI - DockerUI"
echo "========================================="

# The release and beta workflows carry a little shell of their own: read <Version> out of
# the csproj, take the next free beta number, copy the merged PR's `## Changes` section
# into the release notes, pass the beta's VERSION build arg. None of it is reached by the
# e2e suite, and a broken pattern there fails at release time - on main, with an image
# half-pushed. These cases run the same pipelines against the inputs they will see.
# They are copies on purpose: a snippet file that both the workflow and the test sourced
# would make drift impossible to *see*, which is how a shared-helper refactor quietly
# stops testing anything.
bash ci/selftest-release-shell.sh

# The SonarQube upload handling has one branch and one decision (a refused upload fails the
# run), and no part of the e2e suite can reach it. These cases stub the scanner and run the
# block taken out of ci.sh, so a change to that block is seen here rather than on the next
# run that has a SONAR_TOKEN - which is not this run unless CI passed one in.
bash ci/selftest-sonar-upload.sh

# The coverage audit is the one part of the coverage window that decides something (a missing
# report fails the run), and the e2e suite cannot reach it: it runs after the suite, over the
# files the suite left. These cases build those files - a complete tree, an empty one, a
# report whose paths were never rewritten - and run the audit block taken out of ci.sh.
bash ci/selftest-coverage-inputs.sh

# SonarQube Cloud analysis wraps the build steps (the C# analysis rides on the
# dotnet builds, ui/**.ts(x) is picked up by multi-language analysis). Without
# SONAR_TOKEN the pipeline behaves exactly as before. The scanner runs both
# analyses: pushes analyze their branch (sonar.branch.name for non-main), and
# pull_request events analyze the PR (sonar.pullrequest.*, fed in by the
# workflow as SONAR_PULL_REQUEST_*); the SonarCloud GitHub app decorates PRs.
SONAR_TOKEN="${SONAR_TOKEN:-}"
SONAR_ORG="michaeltg17"
SONAR_PROJECT_KEY="michaeltg17_DockerUI"
SONAR_EVENT="${SONAR_EVENT:-}"
SONAR_PULL_REQUEST_KEY="${SONAR_PULL_REQUEST_KEY:-}"
SONAR_PULL_REQUEST_BRANCH="${SONAR_PULL_REQUEST_BRANCH:-}"
SONAR_PULL_REQUEST_BASE="${SONAR_PULL_REQUEST_BASE:-}"
# The checkout is bind-mounted, so its owner differs from the container's root
# (safe.directory keeps the branch fallback working for local runs).
git config --global --add safe.directory "$(pwd)" >/dev/null 2>&1 || true
SONAR_BRANCH="${SONAR_BRANCH:-$(git rev-parse --abbrev-ref HEAD 2>/dev/null || true)}"

# A push to a branch that has an open PR analyzes that PR, not (just) the
# branch: a branch's own new-code period is relative to its own last analysis,
# so the second push of a day would measure new code as one commit's diff and
# the PR's coverage check would silently vanish. A PR analysis scopes new code
# to the PR diff by definition. The workflow's GITHUB_TOKEN looks the open PR
# up through the GitHub API; without it (local runs) this falls back to plain
# branch analysis.
if [[ "${SONAR_EVENT}" != "pull_request" && -n "${SONAR_BRANCH}" && "${SONAR_BRANCH}" != "HEAD" \
      && "${SONAR_BRANCH}" != "main" && -z "${SONAR_PULL_REQUEST_KEY}" \
      && -n "${GITHUB_TOKEN:-}" && -n "${GITHUB_REPOSITORY:-}" ]]; then
  pr_head="$(jq -rn --arg head "${GITHUB_REPOSITORY%%/*}:${SONAR_BRANCH}" '$head|@uri')"
  pr="$(curl -fsS -H "Authorization: Bearer ${GITHUB_TOKEN}" \
        "https://api.github.com/repos/${GITHUB_REPOSITORY}/pulls?state=open&head=${pr_head}" 2>/dev/null \
        | jq -r '.[0] | "\(.number) \(.base.ref)"' 2>/dev/null || true)"
  if [[ "${pr}" =~ ^([0-9]+)\ (.+)$ ]]; then
    SONAR_EVENT="pull_request"
    SONAR_PULL_REQUEST_KEY="${BASH_REMATCH[1]}"
    SONAR_PULL_REQUEST_BRANCH="${SONAR_BRANCH}"
    SONAR_PULL_REQUEST_BASE="${BASH_REMATCH[2]}"
  fi
fi

sonar_enabled() {
  [[ -n "${SONAR_TOKEN}" ]] && {
    if [[ "${SONAR_EVENT}" == "pull_request" ]]; then
      [[ -n "${SONAR_PULL_REQUEST_KEY}" && -n "${SONAR_PULL_REQUEST_BRANCH}" && -n "${SONAR_PULL_REQUEST_BASE}" ]]
    else
      [[ -n "${SONAR_BRANCH}" && "${SONAR_BRANCH}" != "HEAD" ]]
    fi
  }
}

if sonar_enabled; then
  echo
  analysis_args=()
  gate_url="https://sonarcloud.io/api/qualitygates/project_status?projectKey=${SONAR_PROJECT_KEY}"
  analyses_url="https://sonarcloud.io/api/project_analyses/search?project=${SONAR_PROJECT_KEY}"
  if [[ "${SONAR_EVENT}" == "pull_request" ]]; then
    echo "SonarQube Cloud: starting PR analysis of #${SONAR_PULL_REQUEST_KEY} (${SONAR_PULL_REQUEST_BRANCH} -> ${SONAR_PULL_REQUEST_BASE}, michaeltg17/${SONAR_PROJECT_KEY})."
    analysis_args+=(
      "/d:sonar.pullrequest.key=${SONAR_PULL_REQUEST_KEY}"
      "/d:sonar.pullrequest.branch=${SONAR_PULL_REQUEST_BRANCH}"
      "/d:sonar.pullrequest.base=${SONAR_PULL_REQUEST_BASE}"
    )
    gate_url+="&pullRequest=${SONAR_PULL_REQUEST_KEY}"
    analyses_url+="&pullRequest=${SONAR_PULL_REQUEST_KEY}"
  else
    echo "SonarQube Cloud: starting analysis of branch ${SONAR_BRANCH} (michaeltg17/${SONAR_PROJECT_KEY})."
    if [[ "${SONAR_BRANCH}" != "main" ]]; then
      analysis_args+=("/d:sonar.branch.name=${SONAR_BRANCH}")
      gate_url+="&branch=${SONAR_BRANCH}"
      analyses_url+="&branch=${SONAR_BRANCH}"
    fi
  fi
  # The build/CI helper scripts (the icon importer, the Lighthouse summarizer) and the
  # UI build/lint configs (eslint.config.mjs, vite.config.ts) run outside the product:
  # no scenario or browser ever executes them, so they are not coverage-measurable
  # code. The e2e test project is the measurement apparatus itself: its code drives
  # the scenarios but no runner ever executes it under a collector, so counting it
  # as uncovered new code measures the test suite's size, not the product's coverage.
  # None of it is excluded from issue analysis.
  analysis_args+=("/d:sonar.coverage.exclusions=scripts/**,ui/scripts/**,ui/eslint.config.mjs,ui/vite.config.ts,e2e/**")
  dotnet sonarscanner begin \
    /k:"${SONAR_PROJECT_KEY}" /o:"${SONAR_ORG}" \
    /d:sonar.token="${SONAR_TOKEN}" \
    /d:sonar.exclusions="ui/node_modules/**,ui/dist/**,ui/coverage/**,e2e/coverage/**,e2e/scenarios/*/coverage/**,**/bin/**,**/obj/**" \
    /d:sonar.cs.cobertura.reportsPaths="e2e/coverage/api/*.cobertura.xml" \
    /d:sonar.javascript.lcov.reportPaths=e2e/coverage/ui.lcov \
    "${analysis_args[@]}"
else
  echo
  echo "Skipping Sonar analysis (needs SONAR_TOKEN; branch runs also need a branch name, PR runs SONAR_PULL_REQUEST_KEY/BRANCH/BASE from the workflow)."
fi

echo
echo "API: building (Release)."
dotnet build api/DockerUI.slnx --configuration Release
echo "API build passed"

echo
echo "UI: installing dependencies."
cd ui
npm ci --no-audit --no-fund --ignore-scripts

echo
echo "UI: lint."
npm run lint

echo
echo "UI: type check."
npm run check-types

echo
echo "UI: production build."
npm run build
cd ..

echo
echo "E2E: building the test project (Release)."
dotnet build e2e/DockerUIE2E.slnx --configuration Release

echo
echo "E2E: preparing scenario settings files for the non-root dashboard."
# The dashboard container runs as uid 1000 and rewrites the rw-mounted scenario
# appsettings.json in place; on the CI runner the checkout is owned by the
# runner user, so hand the files to the runtime user.
find e2e/scenarios lighthouse -name appsettings.json -exec chown 1000:1000 {} +
# The scenario coverage volumes (the collector entrypoint writes the Cobertura
# report into the mounted directory) need the same ownership to exist first.
# Derived from the scenario directories, not from a hand-written list: a list
# loses a name every time a scenario is added - silently, with that scenario's
# coverage missing. A 'e2e/scenarios/*/coverage' glob is not the same thing and
# does nothing here: a shell glob matches existing paths only, so the directories
# that are missing are exactly the ones it skips. The boot-failure scenarios get
# an unused directory, which is gitignored and cheap.
for scenario in e2e/scenarios/*/; do
  mkdir -p "${scenario}coverage"
done
find e2e/scenarios -type d -name coverage -exec chown 1000:1000 {} +
# Nothing collected later may be an artifact of an earlier run. That rule used to cover only
# the scenario mounts; the collected side of the same measurement was never cleared, so a
# local run handed the scanner an ui.lcov it had not produced (measured on one tree: the only
# ui.lcov present was 26 days old, and the browser dumps beside it a week old - the audit
# below would have reported both as this build's UI coverage).
find e2e/scenarios -path '*/coverage/*' -name '*.cobertura.xml' -delete
rm -rf e2e/coverage/api e2e/coverage/assets
find e2e/coverage -mindepth 2 -maxdepth 2 -type f \( -name '*.v8.json' -o -name 'coverage-error.txt' \) -delete
rm -f e2e/coverage/ui.lcov

echo
echo "E2E: detecting the daemon socket's group."
# The dashboard container runs as uid 1000 and reaches the socket through
# group access; the socket's group depends on the host (root on Docker
# Desktop, the docker group elsewhere, whose gid is assigned dynamically),
# so pass its gid to the scenario compose files (they fall back to 0, which
# covers root:root sockets).
export SOCKET_GROUP_GID="$(stat -c %g /var/run/docker.sock)"
echo "Daemon socket group gid: ${SOCKET_GROUP_GID}"

echo
echo "E2E: running scenarios (docker daemon required)."
dotnet e2e/bin/Release/net11.0/E2E.dll

echo
echo "E2E: collecting coverage reports."
# The scenario dashboards run under the dotnet-coverage collector (the 'e2e-runtime'
# target of the root Dockerfile), which flushes a Cobertura report into each scenario's
# ./coverage mount on compose down - one session-N file per dashboard container, since test
# classes recycle their scenario's environment; the browser dumps the suite wrote land
# under e2e/coverage/.
# Coverage collection is diagnostics: a step that cannot run warns and carries on, and the
# audit at the end of this block is what decides whether the run can report a number.
mkdir -p e2e/coverage/api
for file in e2e/scenarios/*/coverage/*.cobertura.xml; do
  [[ -e "${file}" ]] || continue
  scenario="$(basename "$(dirname "$(dirname "${file}")")")"
  session="$(basename "${file}" .cobertura.xml)"
  if [[ "${session}" == "coverage" ]]; then
    target="e2e/coverage/api/${scenario}.cobertura.xml"
  else
    target="e2e/coverage/api/${scenario}-${session}.cobertura.xml"
  fi
  mv "${file}" "${target}"
  # The Cobertura importer resolves each <class filename> as a real filesystem
  # path on the analysis machine: dotnet-coverage stamps the e2e image's build
  # dir (/src/api/...) into it, and relative paths - even correct ones - match
  # nothing (verified against a local SonarQube: only absolute paths import).
  # The analysis runs with this checkout as its base dir, so rewrite the paths
  # to the files Sonar analyzed here.
  sed -i "s|filename=\"/src/api/|filename=\"${PWD}/api/|g" "${target}"
done

if docker image inspect docker-ui-local:latest > /dev/null 2>&1; then
  # The source maps from the very artifact the tests ran against. Best effort like the rest
  # of the collection: a step that cannot run is reported by the audit below, not by the
  # shell's own exit - 'warn but never fail' has to hold for every step here, not only for
  # the converter.
  if container="$(docker create docker-ui-local:latest)"; then
    docker cp "${container}":/app/wwwroot/assets e2e/coverage/assets \
      || echo "E2E: could not copy /app/wwwroot/assets out of the e2e image; no ui.lcov can be built." >&2
    docker rm "${container}" > /dev/null || true
    npm ci --prefix e2e/coverage --no-audit --no-fund --ignore-scripts \
      && node e2e/coverage/convert.mjs \
      || echo "E2E: UI coverage conversion failed; continuing without ui.lcov." >&2
  else
    echo "E2E: could not create a container from docker-ui-local:latest to copy the built assets from." >&2
  fi
else
  echo "E2E: docker-ui-local image not found; skipping UI coverage." >&2
fi

# --- coverage inputs (begin) ---
echo
# Counting what was collected is the part this run used to skip. Both reports are the whole
# of every coverage measure in the analysis, and a report that never arrived reads as zero -
# so the quality gate judges a picture this build never drew. Measured: one CI run failed
# with 'new_coverage = 78.2 (needs LT 80)' because no browser dump had been written and the
# UI was scored as uncovered; the only line saying so was a converter note in the middle of
# the suite's own output ('ui coverage: no .v8.json dumps under e2e/coverage'), and the run
# still printed 'All CI checks passed' for its own checks.
# A count has to survive the answer zero. 'find' exits 1 for a directory that is not there
# and 'grep -l' exits 1 when no file matches - both are answers this audit asks for - and
# under this script's 'set -euo pipefail' a failing member is the pipeline's own status, so
# the run used to end here with exit 1 and no count printed at all (measured on run
# 52080735054: the converter had just written ui.lcov and the step died one second later
# saying nothing, and the selftest below did not see it because it ran this block without
# -e). '|| true' is what makes an empty answer a number rather than a verdict; a command
# substitution's status is the assignment's, so the '|| true' belongs inside it.
cobertura_reports=$(find e2e/coverage/api -type f -name '*.cobertura.xml' 2>/dev/null | wc -l || true)
# A collected report whose class filenames still name the e2e image's build dir is present
# but unreadable: the Cobertura importer resolves each filename as a real path on this
# machine, so it imports nothing - the same hole as a missing file, and the failure mode
# AGENTS.md records for this very rewrite.
unresolved_reports=$(grep -rl 'filename="/src/' e2e/coverage/api 2>/dev/null | wc -l || true)
browser_dumps=$(find e2e/coverage -mindepth 2 -maxdepth 2 -type f -name '*.v8.json' | wc -l || true)
ui_lcov=absent
# An if, not '[[ -s … ]] && ui_lcov=present': the short-circuit does not end the run (bash
# exempts the first command of an and list), but the condition this line checks is the one
# the audit below turns into a message, and it reads as that condition.
if [[ -s e2e/coverage/ui.lcov ]]; then
  ui_lcov=present
fi
echo "Coverage inputs: C# session reports=${cobertura_reports} with unresolved paths=${unresolved_reports} browser dumps=${browser_dumps} ui.lcov=${ui_lcov}"

coverage_missing=0
if [[ "${cobertura_reports}" -eq 0 ]]; then
  echo "ERROR: no C# coverage session report was collected. Every scenario's dashboard runs under the dotnet-coverage collector (the collector entrypoint of the e2e-runtime image), which flushes one report per container into that scenario's coverage mount; none means the dashboards ran unmeasured." >&2
  coverage_missing=1
fi
if [[ "${unresolved_reports}" -gt 0 ]]; then
  echo "ERROR: ${unresolved_reports} collected report(s) still name /src/api/ paths - Sonar's Cobertura importer resolves real filesystem paths and would match none of them." >&2
  coverage_missing=1
fi
if [[ "${browser_dumps}" -eq 0 ]]; then
  # The suite's own reason, if it had one: a browser session that could not arm or stop
  # JavaScript coverage writes what failed next to the dumps it did not write.
  for note in e2e/coverage/*/coverage-error.txt; do
    [[ -e "${note}" ]] || continue
    echo "       $(<"${note}")" >&2
  done
  echo "ERROR: no browser coverage dump (.v8.json) was written, so every ui/src file is measured as uncovered." >&2
  coverage_missing=1
elif [[ "${ui_lcov}" == absent ]]; then
  echo "ERROR: ${browser_dumps} browser dump(s) were written but the conversion produced no ui.lcov - the built assets or their source maps did not resolve to any ui/src file." >&2
  coverage_missing=1
fi

if [[ "${coverage_missing}" -ne 0 ]]; then
  # A missing input is a failed check, not a note in the log: this script's coverage half
  # exists to measure the product, and a run that measured part of it cannot report a
  # coverage number at all. The other checks still run; the decision is taken at the end.
  echo "Coverage: incomplete - this run cannot report a coverage number." >&2
fi
# --- coverage inputs (end) ---

echo
echo "Lighthouse: bringing up the lighthouse scenario."
# The e2e suite tore down its scenarios, so the audit gets a fresh instance of
# the lighthouse/ scenario (dashboard + demo stacks) with real content on the
# page.
for stack in lighthouse/stacks/*/; do
  docker compose -f "${stack}docker-compose.yml" up -d
done
docker compose -f lighthouse/docker-compose.yml up -d

echo
echo "Lighthouse: waiting for the dashboard to become ready."
ready=
for _ in $(seq 1 60); do
  if curl -fs http://127.0.0.1:5015/health/live > /dev/null 2>&1; then
    ready=1
    break
  fi
  sleep 2
done
if [[ -z "${ready}" ]]; then
  docker compose -f lighthouse/docker-compose.yml logs
  echo "Lighthouse: the lighthouse scenario dashboard did not become ready" >&2
  exit 1
fi

lighthouse_exit=0
# The explicit steps instead of `autorun`: autorun skips the upload step when the
# assertions fail, which is exactly when the reports are needed. upload with the
# filesystem target is what writes the report json/html into .lighthouseci.
# `lhci` is the pinned @lhci/cli the CI image installs (no npx at run time).
lhci collect --config=lighthouserc.cjs || lighthouse_exit=$?
lhci assert --config=lighthouserc.cjs || lighthouse_exit=$?
lhci upload --target=filesystem --outputDir=.lighthouseci --config=lighthouserc.cjs || true

echo
# Persist a score/metric summary next to the reports so the CI artifact shows
# the numbers at a glance. The directory is in .gitignore, so this never
# touches git.
echo "Lighthouse: summarizing the audit reports."
if compgen -G ".lighthouseci/*.report.json" > /dev/null; then
  lhr=$(ls -t .lighthouseci/*.report.json | head -1)
  node scripts/summarize-lighthouse.mjs "$lhr" .lighthouseci/audit-summary.json
fi

echo "Lighthouse: tearing down the lighthouse scenario."
docker compose -f lighthouse/docker-compose.yml down --remove-orphans
for stack in lighthouse/stacks/*/; do
  docker compose -f "${stack}docker-compose.yml" down --remove-orphans
done

# The sonar window closes after every build that feeds it, even when the
# Lighthouse audit failed - the upload and quality gate still stand.
# One exception: a run the coverage audit called incomplete does not upload at all.
if sonar_enabled && [[ "${coverage_missing}" -eq 0 ]]; then
  echo
  echo "SonarQube Cloud: uploading analysis results."
  sonar_end_log="$(mktemp)"
  upload_started_epoch="$(date +%s)"
  if ! dotnet sonarscanner end /d:sonar.token="${SONAR_TOKEN}" 2>&1 | tee "${sonar_end_log}"; then
    # A rejected upload is a failed prerequisite, not something to warn about and
    # carry on: the analysis it would have pushed is the only thing the quality
    # gate below can read, so a run that skips it is a green build that measured
    # nothing. Of the rejections, only one is ours to name, because it is a
    # project setting this flow depends on: SonarCloud refuses a manual upload
    # while the GitHub app's Automatic Analysis owns the project.
    if grep -q "Automatic Analysis is enabled" "${sonar_end_log}"; then
      echo "SonarQube Cloud: the upload was refused - the project has Automatic Analysis enabled (GitHub app). Turn it off in the project's Administration > Analysis Method to run CI-side analysis." >&2
    fi
    rm -f "${sonar_end_log}"
    exit 1
  fi
  rm -f "${sonar_end_log}"

  echo
  # The gate api answers from the latest *processed* analysis: right after an
  # upload it still reports the previous run's verdict (measured values and
  # all). Wait until this upload shows up in the analysis history before
  # reading any verdict.
  echo "SonarQube Cloud: waiting for the analysis to be processed."
  analysis_recorded=0
  analyses_total=0
  for _ in $(seq 1 30); do   # up to ~5 min
    analyses_json="$(curl -s -H "Authorization: Bearer ${SONAR_TOKEN}" "${analyses_url}" || true)"
    latest_date="$(jq -r '.analyses[0].date // empty' <<<"${analyses_json}" 2>/dev/null || true)"
    latest_epoch="$(date -d "${latest_date}" +%s 2>/dev/null || echo 0)"
    if [[ "${latest_epoch}" -gt "${upload_started_epoch}" ]]; then
      analysis_recorded=1
      analyses_total="$(jq -r '.paging.total // 0' <<<"${analyses_json}" 2>/dev/null || echo 0)"
      break
    fi
    sleep 10
  done

  echo "SonarQube Cloud: waiting for the quality gate."
  gate_status=
  gate_forbidden=0
  gate_conditions=-1
  for _ in $(seq 1 36); do   # up to ~6 min
    # A transient or rejected api response must not kill the pipeline: any failed
    # or unparsable response reads as undecided and is retried; the reason is
    # logged so a persistent rejection (plan limits, wrong scope) can be diagnosed.
    gate_response=$(curl -s -w '\n%{http_code}' -H "Authorization: Bearer ${SONAR_TOKEN}" "${gate_url}" || printf '\n000')
    gate_http="${gate_response##*$'\n'}"
    gate_json="${gate_response%$'\n'*}"

    if [[ "${gate_http}" != "200" ]]; then
      echo "Quality gate api: HTTP ${gate_http} $(jq -r '.errors[0].message // ""' <<<"${gate_json}" 2>/dev/null || true)" >&2

      if [[ "${gate_http}" == "403" ]]; then
        gate_forbidden=1
        break   # a plan-level rejection will not lift within the wait window
      fi
    fi

    gate_status=$(jq -r '.projectStatus.status // "UNAVAILABLE"' <<<"${gate_json}" 2>/dev/null || echo UNAVAILABLE)
    # The last response's condition count decides an undecided gate below, so
    # every poll overwrites it.
    gate_conditions=$(jq -r '(.projectStatus.conditions // []) | length' <<<"${gate_json}" 2>/dev/null || echo -1)
    case "${gate_status}" in
      OK)
        echo "Quality gate: OK"
        jq -r '.projectStatus.conditions[] | "  - \(.status): \(.metricKey) = \(.actualValue) (needs \(.comparator) \(.errorThreshold))"' <<<"${gate_json}"
        break
        ;;
      ERROR)
        # An ERROR whose failing conditions carry no measured value is not a
        # verdict: the report has not been computed through yet - a first PR
        # analysis in particular reads like this for a minute after upload,
        # with the gate's conditions present but every measure null.
        if [[ "$(jq -r '[.projectStatus.conditions[]
                        | select(.status == "ERROR" and .actualValue == null)] | length' \
                  <<<"${gate_json}" 2>/dev/null || echo 1)" != "0" ]]; then
          gate_status=IN_PROGRESS
          sleep 10
        else
          echo "Quality gate: FAILED" >&2
          # The measured values, not just which conditions failed: the branch's own
          # measures are not readable through the API on this plan, so the CI log is
          # where the numbers can be seen.
          jq -r '.projectStatus.conditions[] | "  - \(.status): \(.metricKey) = \(.actualValue) (needs \(.comparator) \(.errorThreshold))"' <<<"${gate_json}" >&2
          exit 1
        fi
        ;;
      *) sleep 10 ;;   # IN_PROGRESS / UNAVAILABLE (incl. failed requests)
    esac
  done
  if [[ "${gate_status}" != "OK" ]]; then
    # Plans that cannot read non-main-branch data (Cloud Free) reject branch
    # gate requests with 403: the analysis and its new-code measures are still
    # computed and shown on the branch's SonarQube page, but the gate cannot
    # be read from CI - push runs of such branches warn instead of failing.
    if [[ "${gate_forbidden}" -eq 1 && "${SONAR_EVENT}" == "push" && "${SONAR_BRANCH}" != "main" ]]; then
      echo "Quality gate: not readable through the api for branch ${SONAR_BRANCH} on this plan; see the branch's New Code page in SonarQube." >&2
    elif [[ "${gate_status}" == "NONE" && "${gate_conditions}" == "0" && "${analysis_recorded}" -eq 1 ]]; then
      # The gate's verdict is built from its conditions; when the api returns
      # none at all, there is nothing to measure. That is the state of a
      # scope's first analysis: the new-code period has no baseline before it,
      # so every new-code condition (the whole Sonar way gate) is unmeasurable,
      # and the analysis itself becomes that baseline. An unevaluable gate is
      # not a failed one: the next analysis of this scope is gated as usual.
      echo "Quality gate: no conditions to evaluate for this analysis - it is the scope's first (analyses so far: ${analyses_total}), so no new-code baseline exists to measure against. This analysis is that baseline; the next one gets a gate verdict. See the project's New Code page in SonarQube." >&2
    else
      echo "Quality gate: still ${gate_status:-unknown} after the wait window" >&2
      exit 1
    fi
  fi
elif sonar_enabled; then
  # The gate's coverage conditions are built from exactly the reports the audit above
  # counted. Uploading an analysis whose UI half (or C# half) is empty puts a coverage
  # number on the server this build never measured, and makes that number the baseline
  # the next run is compared against - so the analysis is not uploaded and the run is
  # red for the reason the audit printed.
  echo "SonarQube Cloud: not uploading - a coverage report is missing, so every coverage measure in this analysis would be built from what was not measured." >&2
fi

if [[ "${coverage_missing}" -ne 0 ]]; then
  echo "Coverage: the run failed because a coverage report this build should have produced is missing; the counts and the reasons are above." >&2
  exit 1
fi

if [[ "${lighthouse_exit}" -ne 0 ]]; then
  echo "Lighthouse: the audit failed (exit ${lighthouse_exit})" >&2
  exit "${lighthouse_exit}"
fi

echo
echo "========================================="
echo "  All CI checks passed!"
echo "========================================="
