<!--
The `## Changes` section is not decoration: the release job copies it verbatim into the
GitHub Release notes (`.github/actions/release-notes`), and the beta workflow does the
same for every prerelease. Write those bullets for the person running the dashboard, not
for the diff - "a stack that is removed and redeployed keeps its color", not
"`AppCatalog.IconHue` is now called from `AssembleApp`".

Bump `<Version>` in `api/DockerUI.Api.csproj` only when this merge should publish a release
(AGENTS.md §Releases and beta builds). Never bump it mid-cycle: a beta is published by
the beta workflow, which derives `<Version>-beta.N` and never edits the csproj.
-->

## Changes

- (user-visible changes - these become the release notes)

## Why

- (the reason, the alternatives considered, what was decided and where)

## Verification

- (what was actually run: e2e per scenario with counts, local CI container, builds,
  `npm run check-types` / lint - and anything measured along the way that corrected an
  assumption)

## Docs

- (wiki pages changed - remember the wiki is a submodule: commit and push it **before**
  committing the pointer bump in the parent)
