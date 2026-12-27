# Docker UI

A self-hosted dashboard for Docker Compose stacks: one card per stack with
live state, plus start/stop/restart. .NET 11 minimal API (serves the React
SPA) + Vite/React/TypeScript frontend, communicating with the Docker daemon
through its socket.

## Repository specs

The base rules this project starts from are copied in `specs/`: read `specs/` before changing anything.
The copy is this project's authoritative version (`specs/core.md` §1–§3), so a rule that does not fit
here is narrowed or dropped *in that file*, with one line saying why.

## Layout

- **`global.json` at the repository root** is the SDK every build of this repository uses, and it is the only
  `global.json` in the tree: the test-runner setting that used to sit under `api/` lives here now, because the SDK
  reads both by walking up from the *current working directory* and never from the project file's folder (measured:
  with an impossible version in `api/global.json` a root-invoked build ignores it, and with that file gone the same
  build started inside `api/` names the root file). The pin lives where the build is invoked - the checkout root for
  `ci.sh`, copied to the stage root by the image's `api-build` stage. The version is a floor and `rollForward` is
  `latestFeature`, because every leg that compiles C# runs on the floating `sdk:11.0` image and this machine may
  hold another patch; what the pin guarantees is the loud refusal, not the exact compiler.
- **`Directory.Build.props` at the repository root** is the compiler and analyzer stance for both projects
  (`specs/dotnet.md` §5): nullable on, every analyzer on, every warning an error. MSBuild finds it by walking up
  from each project, so one file at the root governs `api/DockerUI.Api.csproj` and `e2e/E2E.csproj` alike -
  verified with `dotnet msbuild <csproj> -getProperty:DirectoryBuildPropsPath`, which names the root file for both.
  It replaces two files that were the same list of properties apart from one. A project's own csproj never carries
  a compiler or analyzer property.
- `api/` — the .NET solution (`DockerUI.slnx`) and its package versions
  (`Directory.Packages.props`); the
  single `DockerUI.Api` project (csproj) sits in the same folder.
- `DockerUI.Api` — ASP.NET Core minimal API. Feature-based: `Features/Apps`
  (endpoints incl. split/join of stack services into their own cards,
  `AppService`, `AppCatalog`, SignalR hub, background monitor),
  `Features/Apps/Icons` (the icon catalog plus its two one-file endpoints,
  `GET /api/icons` and `GET /api/icons/suggest` — the url belongs to the catalog,
  because a suggestion reads form state and no app exists yet; the folder belongs
  to Apps, because that is where the catalogs live),
  `Features/Health`, `Features/Self` (`POST /api/self/restart` and `POST /api/self/stop` —
  the only verbs that reach the dashboard's own card, which is kept out of both app lists,
  so no card verb can answer for it; they resolve that key themselves and no page calls
  them), `Features/Auth` (`CredentialProvider` reads the
  deployment's credential at boot, `PasswordHash` + `PhcString` verify and
  produce argon2id hashes, the login/me endpoints, the auth requirement and the
  sign-in rate limit). `Settings/` holds `DockerUISettings` (all settings, bound
  from the `DockerUI` appsettings section; the app-state monitor reloads the
  configuration when a settings file changes) and its startup validator, and
  `ObservedState` + `AppStateStore` (the dashboard's own record — the cards it has
  seen, what it measured about them — in `<DataPath>/appstate.json`, never in the
  settings file).
  `Setup/` holds the boot-time wiring, including the two credential command-line
  verbs (`--hash-password`, `--verify-password`) and the API's own description
  (`OpenApiConfigurator`, with the refusals a kind of verb shares in `ProblemResponses`).
   `Program` composes DI (`AddDependencies`); `Configure()` adds the exception
   handler, static files, and the SPA fallback.
- `ui/` — Vite + React SPA. `src/features/apps` holds the single feature
  (types, api, hooks, components); `src/app` is the shell; `src/components/ui`
  is the shared UI kit (button, spinner, notifications).
- `e2e/` — the only tests in the repo; separate xunit v3 + Playwright
  solution (`DockerUIE2E.slnx`) whose `E2E` project (csproj) sits in the same
  folder; the `scenarios/` demo stacks live next to it (part of the project,
  never copied to the test output).
  Each scenario under `e2e/scenarios` is its own DockerUI instance (own port,
  own `appsettings.json`) plus demo stacks; `Environments/` orchestrates the
  compose environments, `Playwright/` holds the browser fixture, the
  `AppsPage` locators for the page itself (cards, menus, the search bar; partials split by
  feature, one file per area) plus one page-object class per dialog component (`LogsDialog`,
  `LanScanDialog`, `IconPickerDialog`, `CardFormDialog` and its two forms, …): a dialog is opened
  through `AppsPage` and answered through its own object, whose name mirrors the ui component, so a
  component two forms share has exactly one object. It also holds
  `RequestRecorder`, the urls a page test watches with, and `Api/` holds
  `ScenarioApiClient`, the one place the suite's HTTP routes live.
  `Tests/Basic/` is one test class per feature area of the basic scenario
  (logs, card actions, shortcuts, …); the basic environment is a collection
  fixture, so those classes share one dashboard and each restores its settings
  file through `ScenarioStateGuard` (#255).

## Domain terms

The words the code uses, what each one means here, and the confusion it is there to prevent. Naming a
thing by anything else is how a bug gets written: the card-key grammar, the three homes of persistent
state and the merge-patch reading of a settings body all assume this vocabulary. The rules about how
these things relate are in `## Conventions`; the table of which name changes when is
`wiki/Architecture.md` §Names and card keys.

| Term | What it means here | The confusion this prevents |
| --- | --- | --- |
| **card** | One tile the grid shows and one thing a verb can act on: a stack, a split-out service, a standalone container, a kubernetes workload, a shortcut, a discovered service. Its identity is its card key, and only card keys are stored or sent. | "app" used for both the tile and the runtime record. A card is what a person sees, hides and orders; the runtime record is what built it, and it can be absent while the card's settings are kept. |
| **app / stack** | A compose project (or a kubernetes workload) as the runtime reports it, with the services inside it. A stack's card is `Docker:<project>`; a service split out of it is its own card, `Docker:<project>:<service>`. | calling a service a stack, or a card a service. The two have different verbs, and a split entry belongs to the stack's settings section. |
| **shortcut** | A link a person typed, in `DockerUI:Shortcuts`, keyed `Shortcut:<name>`. A name they chose, so renaming it moves its settings. | a service a scan found. One is intent, the other an observation; they live in different files and neither becomes the other. |
| **LAN service / discovered service** | An endpoint a scan reached (`Lan:<host>:<port>`) that a person turned into a card. Its url, page title and favicon are one `LanCards` record in the state file. | an operator's card, or anything that belongs in the settings file. A scan adds nothing on its own. |
| **name** | Three different values, and the file says which: `Name` is what the runtime or the person calls the thing, `DisplayName` is the card's title, and a dialog's name field is what is being typed. Display values may collide; a card key never does. | looking a card up by a bare name. Two cards sharing a title is a supported state, which is why the grid labels those cards by their key. |
| **image** | A container image reference a runtime publishes (`nginx:1.27`). An API call names it `containerImage`; `DockerUI:Icons[].Image` is a match pattern in that section's own schema. | the icon's own picture. On an icons endpoint a bare `image` reads that way, which is the one genuinely ambiguous seam this api had, and why the query value is spelled out. |
| **catalog app id** | The key of an entry in an icon catalog - the built-in `app-icons.json` or this deployment's `DockerUI:Icons` (`radarr`, `postgres`). | a card name: the name path of the icon chain is a card's display name matched *against* catalog app ids (exact, then a similar one), not a lookup by name. |
| **runtime** | The docker daemon and the kubernetes API - what is running now, read through the socket. `AppSource` is which one a card came from. | the dashboard's own record. What the app observed is `appstate.json`; what the runtime reports is never stored, and the runtime flow wins over a scan's list but not over a person's cards. |
| **transitioning** | One of the three card states (`AppState`), and the only one not settled: the runtime says of one of the card's units that it is in between - the daemon's `(health: starting)`, a pod that is `Pending` or carries a deletion timestamp. Computed from this reading, stored nowhere. | a verb the dashboard was asked for. The in-flight bar a client draws (green/red, because it knows the direction) and this state (the accent colour, because it knows none) are two different claims. And a graceful stop is *not* one of these: a container inside its stop grace reports `running` with no marker at all. |
| **known apps / newness** | The baseline of card keys the dashboard has seen (`KnownApps` in the state file). The first observation is the baseline; a card key that appears later badges as new. | a redeployed stack looking new because its container id changed. Pruning the baseline is what would cause that, so it only grows. |
| **scenario** | One DockerUI instance plus its demo stacks under `e2e/scenarios` - the unit the suite starts, points a browser at and tears down. | a test. A test asks the dashboard through `ScenarioApiClient` and its own scenario's fixture, never through a hand-written file path or url. |
| **endpoint** | A host and a port something answers on. A LAN scan's rows and a discovered card's key are that pair; dedup is by `(host, port)`. | a URL path or a card. One host serving two probed ports is two rows, and one card may be pointed at either. |

## Conventions

- A url is **normalized by the UI and guarded by the API**, and the two rules are not the same rule.
  `ui/src/lib/url.ts` normalizes what a person types: `://` or `:?` counts as an explicit scheme,
  anything else is https-prefixed so `host:port` keeps working — so the value the dashboard sends is
  already absolute. `Domain/AbsoluteUrl` is the guard and the only place that decides whether a stored
  string can be opened: the shortcut verbs and a card's url override both call it, because a settings
  file written by hand and a request from an agent must not disagree about what the same card opens.
  It is not there for the UI's dialog, which is *stricter* about a scheme-less value (no bare words,
  `localhost` excepted) and normalizes before sending — it is for the client that has no dialog. One
  difference is a setting, not a validation: a blank url on the card-settings verb is the operator
  clearing the override, the third case of the merge patch, so it is never refused.
- **A scheme that comes from a port number is a decision, not an oversight.** The three places that build a
  card's url from what the runtime publishes (`AppCatalog.ResolveUrl`, `KubernetesAppRuntime.ResolveKubeUrl`,
  `LanScanner.BuildUrl`) use plain http for every port that is not 443/8443, because that is what answers
  there: nothing in a published port, a NodePort or a scanned endpoint says the workload behind it speaks TLS,
  and a guessed https makes the card's url a page that does not open — a worse answer than the plain one that
  does. Each carries a documented `S5332` suppression for exactly that reason, so the finding stays closed
  rather than suppressed by habit, and an operator who knows better pins an https url in the card's own
  settings, which is what the override above is for.

- **A suggestion is asked about a card, never about a picture.** `GET /api/icons/suggest` takes `cardName`
  (the title a card would carry) and `containerImage` (an image reference a runtime publishes, repeatable),
  because those are the two different things a caller holds: one is matched against catalog app ids, the other
  against the catalog's image keys, and a bare `image` on an icons endpoint reads as the icon's own file.
  The internal names follow the same words (`AppCatalog.TryCatalogIconByName`, `containerImages`) because one
  helper answers both a card build and a suggestion, and `IAppIconCatalog.TryGetIconForName` documents that a
  card display name is matched *against* app ids (exact, then a similar one). The settings section's own
  `DockerUI:Icons[].Image` keeps its name: inside that schema it is a match pattern, not a picture either.

- **The API describes itself, and that description is part of the boundary.** `Setup/OpenApiConfigurator`
  turns the mapped endpoints into `GET /api/openapi.json`; it is generated from the routes, so it cannot name
  one this build does not have, and it is served under `EndpointsMapper.BasePathPrefix`, which is what puts it
  behind the same fallback policy as the calls it describes — a locked dashboard answers 401 for the document
  too, because it is a map of what a caller may change. A verb's `.WithSummary`/`.WithDescription` and its
  success type (`.Produces<AppDto>`) are written **at the endpoint**, because that is the text a script or an
  agent tool reads, and its refusals come from one helper (`Setup/ProblemResponses`) so the answers a card verb
  can meet are stated once rather than twenty times. `info` states the three rules no url can tell a caller —
  the card-key grammar, the RFC 9457 problem shape, the merge-patch reading of a settings body — and its version
  is `Setup/ProductVersion`, the same string the dashboard menu shows, so a client and a person are told one
  thing about a build. Per-operation `security` is written by the transformer because the requirement comes from
  the fallback policy rather than from anything an endpoint declares; the exceptions are read from the endpoints'
  own path constants (`LoginEndpoint.Path`, `GetMeEndpoint.Path`, `HealthEndpoints`), never retyped, so the
  document cannot disagree with what is mapped. The health probes are the anonymous surface **outside** the
  document — they are not discoverable endpoints, and a probe is not a resource a client calls — and
  `wiki/API.md` names the same exceptions for the same reason, which is the one place the two have to agree.
  Testing this boundary stays in the e2e solution, the only test project: `e2e/Api/ScenarioApiClient` names every
  route, `e2e/Tests/Basic/OpenApiDocumentTests` asserts what the document says about them, and the
  locked-dashboard half sits with the auth scenario that keeps the document closed.
- TypeScript: a context menu's trigger zone is what its `AppMenu` wrapper renders **in the
  DOM**, never what it nests in the component tree. React bubbles a portal's events up the
  component tree, so a dialog opened from a card would otherwise answer a right-click that
  belongs to the page behind it; `AppMenu.handleContextMenu` returns when the event's target
  is outside `currentTarget`, which leaves the browser's own menu to that surface.
- TypeScript: the top bar is **inside the panel it stays at the top of**. `app-page.tsx` puts
  `<header>` first in the scroll container it pins (`sticky top-0`, the theme's header colour at
  85%, `backdrop-blur-xs`), so a row of cards travels *behind* the bar instead of ending at its
  edge (#285) — a clipped row reads as a broken layout, and a bar outside the scroller can never
  blur what passes under it because it never passes under anything. Two things follow from that
  nesting and are each stated once: `scroll-pt-20` on the panel is what makes the browser's own
  scroll (a tabbed-to card, in-page find) stop below the bar rather than behind it, and the bar
  answers a `contextmenu` over itself (`stopPropagation`) because the dashboard menu's trigger zone
  is the area below it, as it was while the bar stood outside the scroller. That nesting is also why
  `AppsPage.OpenDashboardMenuAsync` right-clicks below the bar's box rather than at the area's
  top-left corner, and why a test that wants the panel's own space measures `AppsPage.Header` first.
- TypeScript: a logs search is a view over a read, never a query parameter:
  `ui/src/features/apps/log-lines.ts` filters the text `GET /apps/logs` already
  returned (the term never leaves the browser, so typing costs nothing and the read
  stays what it was), and it keeps a unit's `=== <unit> ===` heading beside any line
  under it — which container an answer came from is part of the answer, and a unit
  with no match leaves the list.
- A log read is bounded by **bytes**, and the terminal is the renderer of record.
  `tail=500`/`tailLines` bound lines and a line has no size — a container redrawing one
  status line makes "500 lines" one line of megabytes — so `ContainerLogs` reads the
  daemon's multiplexed frames into a rolling window of the newest bytes
  (`MultiplexedStream.ReadOutputAsync`; `ReadOutputToEndAsync` buffers the whole log),
  `KubernetesAppRuntime` passes the API's `limitBytes`, and `LogTail.KeepLatest` keeps the
  newest bytes of one unit's output and reports `Truncated`, which the log DTOs carry and
  the dialog states. Nothing rewrites `\r` or `ESC[2K]` on the way to the browser:
  `log-terminal.tsx` (xterm, built-in DOM renderer, `import()` only while a dialog is open
  so the entry chunk and the Lighthouse budget stay put) is what collapses a redraw run to
  the frame that survives it. A search (#240) filters the same text, so it works over a
  terminal unchanged.
- Central package management: add package versions in the solution's
  `Directory.Packages.props` (`api/` for the API, `e2e/` for tests — one list per restore graph, which is
  also what `.github/dependabot.yml` points a NuGet ecosystem at; `Serilog` is the one id in both, at the
  same version, so raising it is two edits),
  references in csproj files. A *transitive* version is raised the same way — a
  `PackageVersion` entry, with `CentralPackageTransitivePinningEnabled` already on for both projects in the
  root `Directory.Build.props` — because a fresh restore audits the whole graph and
  `TreatWarningsAsErrors` turns a published advisory into NU1903, a build error
  (YamlDotNet, GHSA-r5w3-c3gf-w53h, is `KubernetesClient`'s, pinned to the patched
  release; no `KubernetesClient` version ships that YamlDotNet yet, so bumping it is
  not the fix).
- The API response interceptor in the UI unwraps `response.data`; use the
  `http.get/post` helpers from `ui/src/lib/api-client.ts` for typed calls.
- The first observation is a baseline, never an action: the app-newness baseline
  (`AppStateStore.MarkAppsObserved` writing `KnownApps` in `appstate.json`) and the settings-file
  watch (`AppStateMonitor.RefreshConfigurationIfChanged`, its `DateTimeOffset.MinValue`
  sentinel) both treat their first observation as the baseline and act only on later
  changes. The `KnownApps` baseline grows on purpose — pruning it would re-tag a
  redeployed stack as new. A third case of the same rule is a *removal*:
  `AppService.PruneStaleSplits` drops an `AppSplits` service only after two consecutive app-list builds
  report no card for it, because one build with no container is what a compose recreate looks like from
  here, and losing a person's layout is not the price worth paying for a tidier file.
  What is observed is a set of **card keys**, so every kind of card
  is in it — a container, a shortcut, a discovered service — and its 'new' badge is stamped
  from that one observation (`AppService.PersistAppNewness`, `BuildShortcutApps`): a card
  that just appeared has to be findable whatever brought it. On the first build after this
  reaches an existing install, every shortcut and LAN card that predates it badges once,
  because its key was never in a baseline that only ever held runtime cards; each clears
  on the first interaction, and no card is hidden or reordered by it.
- A card's **state is what this reading says**, never what was asked: `AppState` is
  `Running`/`Transitioning`/`Stopped`, `AppCatalog.AssembleApp` is the only place it is decided, and it is
  decided from the units both runtimes already return (`RuntimeAppUnit.IsTransitioning`) — there is no
  operation registry and nothing is remembered between two reads. `Transitioning` is only the runtime's own
  marker: the daemon's `(health: starting)`, which a status line carries for the whole of a health check's
  start period, or a pod that is `Pending` or carries a deletion timestamp (its drain). Three near-misses stay
  out on purpose: `restarting` is the restart policy's backoff, which `GetContainerProblem` already names as
  crash-looping; `created` may be a container nobody ever started, so calling it a transition would be this app
  inventing an intention; and a **graceful stop has no marker at all** — measured on Docker 29.10, a container
  inside its `stop_grace_period` keeps reporting `running` / `Up N seconds` in the list *and* in the inspect,
  with no `(stopping)` of any kind, until the daemon kills it — so no reading can tell a stopping app from a
  running one, and only the client that asked knows. The UI keeps the two claims apart the same way: the bar a
  verb in flight draws is green or red because that client knows the direction, the bar for a runtime
  transition uses the dashboard's accent because it claims none, such a card is not dimmed, and the verbs are
  gated by `state === 'stopped'` rather than by `isRunning` — a card the runtime is bringing up still needs a
  **Stop** and never a **Start**. The fixture that holds a transition open long enough to assert on it is
  `e2e/scenarios/basic/stacks/warm-stack` (a health check with a day-long `start_period`, whose failing probes
  the daemon ignores during that period); `CardStateTests` asks it both at the wire and in the page.
- A card's identity is its **card key**, never a name: `AppKey` (`api/Domain/`) is the
  grammar (`Docker:<project>`, `Docker:<project>:<service>`, `Docker:Container:<name>`,
  `Kubernetes:<ns>:<Kind>:<name>`, `Shortcut:<name>`, `Lan:<host>:<port>`) and the only way
  to build or read one. Keys address both persisted files: the settings file's `Apps`,
  `AppSplits` and `Order`, and the state file's `KnownApps`, `Apps` (with `New`,
  `LastReplicas` and `PodSpec`) and `LanCards`. In either file a key is always a **value**
  (`{"Key": "Docker:<project>", …}`; `Apps` and `AppSplits` are lists), never the JSON property
  name an entry is filed under: the configuration provider splits property names on `:`, which
  every key contains, so a key written as a name arrives cut in half (verified with a minimal
  `ConfigurationBuilder` probe: a plain `:` and a JSON-escaped `\u003A` both split, only a literal
  backslash survives — and a map-form section binds to entries whose `Key` is null). For the same
   reason the API takes keys as `?app=<key>` query values, never path segments — a
   shortcut name may contain `/`, `#` or `:`. Keys also address the hub and the UI's
   card map. `AppDto.Key` is unique; `Name` (what the runtime or user calls it) and
   `DisplayName` (the title) are display values and may collide — two cards sharing
   a title is a supported state, and the grid labels those cards with their key
   (`ui/src/features/apps/card-key.ts`). Nothing may look a card up by a bare name.
   In the settings file, an entry with no `Key` or with an unqualified key is a
  boot error naming the section and the entries it found (`DockerUISettingsValidator`) — that
  includes the map form older versions wrote, which cannot be read at all for the `:` separator
  reason above. A silently ignored entry would drop a hidden card, a pinned order or a color;
  there is no migration from the old name-keyed settings on purpose.
- The runtime flow wins over a LAN scan's list, never over an operator's cards: the scan marks an
  endpoint a docker/kubernetes app or a shortcut already opens (`LanService.GetCoveredEndpointsAsync` →
  `coveredByRuntime`, `existingShortcut`, `existingCard`) instead of hiding it, and the row says which
  card covers it. The person reading the list decides - "Add anyway" is how a deliberate second card
  for one address is made - and nothing is added, hidden or removed by a scan on its own. Dedup is by
  `(host, port)`, never by a card's name: `LanScanner` yields one finding per open endpoint, so one
  host serving two probed ports is two rows.
- A LAN scan is a job the dashboard owns, not a request that answers with cards. `LanService` runs one
  at a time (a second start 409s), can be stopped where it stands, keeps its rows in memory for the
  process and never on disk, and pushes its counts over the hub (`lanScanUpdated`) as its two passes go:
  an ICMP-echo liveness pass (`SOCK_DGRAM`, not `Ping` - the image has no `ping` program; where the
  socket is refused every address goes on to the port sweep, which is slower but still right), then the
  port sweep of the addresses that answered. Only the rows a person selects become cards
  (`POST api/lan/scan/add`): one `ObservedLanCard` record in the state file plus the ordinary
  `DockerUI:Apps[key].Hidden` setting, and those rows leave the list. `DockerUI:Lan` therefore holds
  only what is true of the network - the subnet to offer, the addresses to leave out, whether to browse
  mDNS. There is no `Ports` setting: the range belongs to the run, so a list of ports cannot go stale
  in a file, and what a scan was asked for is part of its snapshot, not of the settings.
- A shortcut is something a person typed; a discovered service is something the dashboard saw,
  and they live in different files. `DockerUI:Shortcuts` carries only hand-added links (`Name`,
  `Url`, `Icon`) and addresses them as `Shortcut:<name>`; what a LAN scan observed lives in the
  state file under `LanCards`, one record per endpoint keyed `Lan:<host>:<port>` (its url, its
  page title, its favicon). `AppService.BuildShortcutApps` merges both into the grid: a
  discovered card's name comes from its own endpoint (`AppKey.DefaultNameOf`) and its display
  name prefers the observed title - but only a title that names the service: `LanEnricher` takes
  nothing from a page whose words are the status it answered with, a web server's own default page,
  or the address itself, because for such an endpoint the address is not a last resort but the
  better name. Nothing a scan saw may go into the settings file, and no discovered service becomes
  a shortcut. Every choice about a card - hidden, name, icon, url,
  place in the order - is the same `DockerUI:Apps[key]` + `DockerUI:Order` setting whether the
  card came from a container, a shortcut or a scan (`AppService.TryResolveCardAsync`,
  `SettingsStore.SaveAppHidden`).
- A settings verb patches, it does not overwrite. `SetAppSettingsEndpoint` reads its body as a JSON
  merge patch (RFC 7386) and `SettingsStore.SaveAppSettings` takes each member as a
  `SettingsMember<TValue>`: a member the request leaves out is untouched, a value writes one, `null`
  removes one — which is how a field goes back to what the runtime resolves. The one type covers text
  (name, icon, url) and a number (`Color`) because the three answers are the same shape for either;
  the value is written in the type the file would hold by hand, so a hue is a JSON number. A card's
  `Icon` is tri-state and its three answers are three settings: a path, `""` (the operator's own
  "no icon", which suppresses the inference below) and no member at all (no decision). `AppDto` keeps
  that apart too — `IconOverride`/`UrlOverride`/`ColorOverride` are what the operator set,
  `Icon`/`Url`/`Color` what the card shows — and a dialog prefills from the overrides: a form
  prefilled from resolved values turns an ordinary save into an override nobody chose, and "take it
  back" would have nothing to mean.
- A hue is persisted only when a person chose it — by hand in the file or in a card's dialog. The app
  never invents one: `AppCatalog.IconHue(source, key)` is the only place a default hue is resolved (a
  hash of the source and the card key), so a settings file with no `Color` member and every card
  nobody touched still reproduce their colors in a fresh process. `AppUserSettings.MaxIconHue` is the
  one bound, read both by the settings validator (a hand-written `Color` outside it is a boot error)
  and by the verb that saves one. A card's dialog offers the wheel in steps plus `Auto`, and
  `Auto` *removes the member* rather than writing the derived number — that is the difference between
  a color that was decided and a color that is derived, and it is why a stack that is removed and
  redeployed keeps its color while an untouched card keeps nothing in the file. A shortcut created
  through its dialog is the one color written by a verb other than the settings one
  (`ShortcutService.CreateAsync`): the card-settings verb addresses a card by its key, and a card that
  does not exist yet cannot be addressed. A hue moves with the card, not with the key it was filed
  under first — `SettingsStore.RenameAppEntry` re-keys the whole entry when a shortcut is renamed.
  Choosing `Auto` *while renaming* therefore moves the color once, because the derived hue follows the
  new key: deliberate, and only ever on an explicit `Auto`.
- A settings entry about a card that is **absent** is dormant intent, not a lie: the file keeps a stack's
  split, color, name and hidden state while that stack is not deployed, because a stack comes back, and
  nothing is pruned from the file merely because its card is missing. What *is* corrected is a member that
  contradicts a card the runtime does have — `AppService.PruneStaleSplits` and `SettingsStore.RemoveStaleSplits`
  drop an `AppSplits` service whose stack is present and reports no such service, two app-list builds later
  (the baseline rule above), which is how a compose-file edit stops leaving a name behind. **Join** still
  removes an entry by hand, and an entry left with nothing to say goes, exactly then.
- Persistent state has exactly three homes, and every value belongs to one of them:
  the **settings file** is intent (git-tracked, hand-editable, rewritten in place — cards by
  card key, order, splits, the shortcuts a person typed, the auth *mode* and *where* the
  credential lives);
  **the state directory** (`DockerUI:DataPath`, default the application directory — one
  path, created and proven writable at boot, named in every error about it) holds what the
  app owns and regenerates when missing: `auth.key`, the session signing key, the
  `data-protection/` key ring that signs a session cookie (every key is written inside that
  directory, never staged through the system temporary directory, because a read-only root
  would then store nothing and say so only in the log (#306), and
  `appstate.json`, what the app *observed* — the baseline of cards it has seen (which is
  what makes a later one look new), a kubernetes workload's replica count from before its
  last stop, a standalone pod's spec snapshot, and one `LanCards` record for each
  discovered card — for each endpoint a person turned into a card (its url, its page
  title, its favicon), which is where that card comes from. What a scan merely reached
  is not persisted: its rows live in memory, and only a chosen row has a record. An observed value never goes in the settings
  file: that file's whole value is that a `git diff` of it is a change someone made on
  purpose (#273). Per-card entries in both files are **lists whose entries carry a `Key`
  value**, never maps keyed by the card: `:` is the configuration provider's path separator,
  so a card key can never be a JSON property name; `SettingsStore` and `AppStateStore`
  share that traversal (`CardEntries`).
  The dashboard's **credential** is the third home: a read-only file the *deployment*
  supplies (`Auth:PasswordHashFile`) and that the app **never writes**. One shape,
  one setting: the file holds an Argon2id verifier, never a password, and the image's own
  `--hash-password` verb is how a deployment makes one. That trade belongs on the record: a
  deployment whose secret store holds a password used to mount it and name the path, and now it
  stores the hash instead, so the password stops being what it keeps (#303).
  There is deliberately no in-app change-password flow: writing the credential means taking
  responsibility for the secret store, which is the deployment's (Keepass, a secrets engine,
  a swarm secret), not this app's. Nothing may hold the credential itself — the settings
  file never carries a password or a hash — and the credential is never derived from the
  daemon. A password change is a file edit plus a restart, and the boot log and
  `GET /api/auth` both say so.
- **A settings file is refused only for a contradiction in what this build reads** — that is the
  whole job of `DockerUISettingsValidator`: password mode with no credential file, `DataPath` set in
  the file *and* in the environment, an `Apps` or `AppSplits` entry with no `Key`, an `Apps` section
  still written as a map, one card named twice, a `Color` outside 0-359. It never refuses a key this
  build simply stopped reading: there is no migration and no back-compat layer, so an old key is
  inert. A rule that rejected one would be a rule about a file nobody wrote. The scenarios named
  `legacy-card-names` and `broken-card-settings` are where the refusals that *do* exist stay honest.
  The credential setting a dashboard used to have (`Auth:PasswordFile`) is the case where inertness
  and a refusal meet: the key is not read, so the file has no credential, and the boot refuses it as
  *password mode with no credential* — naming `Auth:PasswordHashFile` as the thing to write. That is
  the whole of the migration #303 chose not to write, and `auth-without-credential` is where that
  message stays true.
- Hash format is split the same way: `PhcString` knows only the PHC grammar (and its base64
  padding convention), `PasswordHash` owns the policy — argon2id, the accepted parameter
  floor, the legacy `PBKDF2-SHA256` format. A future algorithm change edits `PasswordHash`
  alone; the parser never needs to know what a good hash is.
- **A card key names the thing that survives a restart, never the thing that does not.** In
  docker that is the compose **project** (the `com.docker.compose.project` label — the compose
  file's directory unless a `name:` or `-p` says otherwise) plus the `services:` entry: a
  container id changes on every recreate and a container name changes when a service is
  scaled, so neither is an identity. In kubernetes it is the namespace, the kind and the
  **workload** name: a Deployment's pod names get a new random suffix on every rollout, which
  is exactly why a standalone pod's spec is snapshotted in the state file rather than keyed
  by the pod. A shortcut is keyed by its name — renaming it therefore moves its settings — and
  a discovered service by the endpoint it answers on (`Lan:<host>:<port>`), because no name
  it publishes is stable enough to key on. The glossary, with the table of which name changes
  when, is `wiki/Architecture.md` §Names and card keys (the domain model).

## Code standards

- C#: `using` directives and short type names (not inline fully-qualified
  names); file-scoped namespaces, primary constructors, expression bodies
  where short.
- C#: no magic strings or numbers; prefer `nameof`, constants, or well-named
  variables.
- Both solutions build warning-free (`AnalysisMode=AllEnabledByDefault` +
  `TreatWarningsAsErrors`), so new code must not add analyzer warnings.
- E2E C#: a test method's body is one **Given/When/Then sequence**, marked at the phase boundary:
  a bare `// Given`, then `// When: <what is asked>` and `// Then: <what that answer must be>` —
  one line each, its own line, lowercase, no trailing period, inside the block they mark. The text
  names this scenario's things (`the warm stack`, `the state file`, `the covered row`), and a
  `Then` states the failure the method exists to catch: the method name says what was asked, the
  `Then` says what has to be true, so a reader who only reads the comments knows what the test
  guards (#287). A bare `// Given` is an **existence claim** — what the method relies on — never
  "these lines create state": an arrangement no real test may skip is built by a helper
  (`CardStateTests.WaitUntilCardStateAsync` polls the app list until a card reports the state, and its
   timeout names the state that never arrived) or asserted by an earlier `When`/`Then`. Several
  act-and-answer rounds are several `When`/`Then` pairs in execution order, and a `finally` that
  only puts the dashboard back is not a phase.
- TypeScript: strict mode, kebab-case files/folders, LF line endings, `@/`
  alias to `ui/src`. Tailwind is configured **in CSS**: the theme (the shadcn-style
  colour tokens, the `xs` breakpoint, the two animations the dashboard draws) are
  `@theme` blocks in `ui/src/index.css`, and the Vite plugin is the only wiring —
  there is no `tailwind.config.*` to edit (#245). A utility's step name is what it
  renders: v4 renamed the bare spellings, so `shadow-xs`, `rounded-sm` and `blur-xs`
  are the values this app has always drawn, and `eslint --fix` — the lint plugin reads
  that same `index.css`, which is why `cssConfigPath` is set in `ui/eslint.config.mjs` —
  keeps class lists in the compiler's order.
   A preflight difference is a rule to write, not a note to accept: v3 drew
   `button, [role=button] { cursor: pointer }` (with `:disabled { cursor: default }`) and
   `ol, ul, menu { margin: 0; padding: 0 }`, v4 does not, and since this dashboard is a grid of
   `<button>` cards whose dialogs carry step lists, `index.css` re-declares all three in
   `@layer base`.
- TypeScript: text the interface says is written with typographic quotes — a no-match
  message that repeats what you typed — uses the literal characters (`“`, `”`, `…`,
  `—`, `’`), never HTML entities: the JSX transform decodes entities, so both work, and
  only one of them reads the way the message renders. Straight quotes are not an option:
  `react/no-unescaped-entities` is on in `ui/eslint.config.mjs`, and it rejects a literal
  `"` in JSX text.

## Commands

```bash
# API
dotnet run --project api/DockerUI.Api.csproj   # dev on :5000
# The warning-free claim, asked the way CI earns it: analyzers speak when a project compiles, so an
# up-to-date tree reports "0 Warning(s)" whatever its state. -t:Rebuild (or dotnet clean first) is the
# only local command that reports the real count.
dotnet build api/DockerUI.slnx -c Release -t:Rebuild

# UI (from ui/)
npm install
npm run dev                                 # :3000, proxies /api -> :5000 (ws)
npm run check-types
npm run lint
npm run build                               # tsc + vite build (base=/)

# Product
docker compose up -d --build                # http://localhost:5000

# E2E (Docker Desktop must be running)
dotnet build e2e/DockerUIE2E.slnx -t:Rebuild
dotnet e2e/bin/Debug/net11.0/E2E.dll
# Builds the DockerUI image once, then brings up the basic/settings/error/
# lan/readonly-settings/kubernetes scenarios, the auth scenarios
# (auth-hash-file/-open-with-credential/-without-credential/-weak-hash/-rate-limited),
# the settings-file-refusal scenarios (legacy-card-names, broken-card-settings) and
# the state-directory scenarios (state-path, state-path-unwritable,
# state-path-conflict, state-path-ring-unwritable), ports 5010-5028, and tears
# them all down afterwards (the
# three indexers add 9117/8191/8192). The kubernetes scenario needs kind + kubectl
# in PATH, and creates a kind cluster on the daemon (see the k8s gotcha below). The
# scenarios whose name says 'unwritable', 'conflict', 'broken' or 'legacy' never
# become ready - their fixtures assert the dashboard refuses to start and say why.
# The state-path dashboard also runs with an unwritable $TMPDIR (APP_TMPDIR in its
# compose file, honoured by e2e/coverage/collect.entrypoint.sh for the app process
# only - the collector needs a writable /tmp for itself). Nothing the app writes may
# go through the system temporary directory, and without that mount the suite cannot
# tell a key ring that holds keys from one that never holds any.

# Local CI (the build/test checks GitHub CI runs: Dockerfile.ci runs ci.sh,
# which also audits the dashboard with Lighthouse CI after the e2e scenarios.
# The one check that lives on GitHub is .github/workflows/workflows-lint.yml -
# its answer is a code-scanning annotation, see the Gotchas bullet on it.)
docker build -t docker-ui-ci:latest -f Dockerfile.ci .
# <ws> is the checkout as a POSIX path (E:\1\Repos\docker-ui ->
# /e/1/Repos/docker-ui on Docker Desktop); client and daemon must see
# the same path, so mount the checkout onto that path.
docker run --rm --network host -w <ws> -v <ws>:<ws> \
  -v //var/run/docker.sock:/var/run/docker.sock docker-ui-ci:latest
```

## Gotchas

- Docker.DotNet 3.125.x client construction:
  `new DockerClientConfiguration(endpoint, credentials, ...).CreateClient(apiVersion)`
  with `unix:///path/to.sock` or `npipe://./pipe/docker_engine` URIs.
  `WaitBeforeKillSeconds` is `uint?`. Container list responses expose `ID`
  (not `Id`) and `Labels` as `IDictionary<string,string>`.
- k8s (client) package: `V1Patch` is a record —
  `new V1Patch(body, V1Patch.PatchType.MergePatch)` — and template changes
  (the `restartedAt` rollout annotation, the DaemonSet stop marker) go out
  as merge patches, which apply atomically server-side and remove keys when
  set to `null` (RFC 7386); a read-modify-write `Replace` loses races with
  the controller's status updates. The scale subresource's PUT/replace
  requires the object name in the body
  (`new V1Scale { Metadata = new V1ObjectMeta { Name = name } }`) or the
  API 400s with "name must be provided". `DeleteNamespacedPod...` returns
  the deleted pod, and `HttpOperationResponse<T>` exposes `Response` /
  `Body` (there is no `StatusCode` property — use
  `ex.Response.StatusCode` on `HttpOperationException`).
- Recreating a standalone pod (start after stop, restart): delete the pod,
  then **wait until it is gone** before creating the replacement — a
  deleting pod lingers (terminating) until the kubelet finishes, and a
  create with the same name in that window 409s ("object is being deleted:
  already exists").
- A pod that is still draining from a stop keeps `phase: Running` while it
  terminates, so "is running" for a unit must mean
  `DeletionTimestamp is null && phase is Running`, or a start issued during
  the drain is skipped as a no-op.
- `kubectl config view` redacts certificate data; use `--raw`
  (`kubectl config view --raw --minify --context <ctx> > kubeconfig.yaml`)
  when a kubeconfig must work as-is, and `kind export kubeconfig` for kind.
- CI audits the dashboard with Lighthouse CI (`lighthouserc.cjs` at the repo
  root; `@lhci/cli` pinned as a global install in `Dockerfile.ci`, so ci.sh
  runs `lhci` directly — collect/assert/upload steps, not `autorun`, which
  drops the reports when assertions fail): after the e2e scenarios it brings
  up the dedicated `lighthouse/` scenario on :5015 (its own compose project with
  its own demo stacks, registered in `KnownApps`), asserts the category score
  thresholds and the core metric budgets (LCP ≤ 3000 ms, TBT ≤ 200 ms,
  CLS ≤ 0.1; throttled mobile profile; keep the thresholds just below the
  measured baseline), tears it down, and uploads the `.lighthouseci/` reports
  (plus a `scripts/summarize-lighthouse.mjs` score summary) as the
  `lighthouse-audit` CI artifact (upload-artifact needs
  `include-hidden-files: true` for the dot-directory). A local run is
  `npx --yes @lhci/cli@0.16.0 autorun --config=lighthouserc.cjs` with the
  lighthouse scenario up (its `stacks/` plus
  `docker compose -f lighthouse/docker-compose.yml up -d`).
- CI also runs the SonarQube Cloud analysis when `SONAR_TOKEN` is passed into
  the container (`-e SONAR_TOKEN`, plus `SONAR_EVENT`/`SONAR_BRANCH` and the
  PR context `SONAR_PULL_REQUEST_KEY/BRANCH/BASE` from the workflow; all passed
  via the step's `env:`, never expanded inside the `run:` block): `ci.sh`
  wraps the builds in `dotnet sonarscanner begin`/`end` (scanner + JRE + jq
  baked into `Dockerfile.ci`) and then polls the quality gate, failing on
  ERROR. A push to a branch with an open PR analyzes that PR (ci.sh looks it up
  through the GitHub API with the workflow's GITHUB_TOKEN, then passes
  `sonar.pullrequest.key/branch/base`, with the QG polled for
  `pullRequest=<key>`): a branch's own new-code period is relative to its own
  last analysis, so a branch push measured as new code only the last commit's
  diff (0 coverable lines) and the PR's coverage check disappeared instead of
  improving; the PR analysis scopes new code to the PR diff by definition, and
  the SonarCloud GitHub app decorates the PR. Branch pushes without an open PR
  fall back to plain branch analysis (`sonar.branch.name` for non-main).
  The S-rules arrive as build warnings from the analyzers `sonarscanner begin`
  injects into that wrapped build (`warning S5332: ...
  [api/DockerUI.Api.csproj]`), so a plain local `dotnet build` never shows one -
  which is why a rule can reach the gate unseen. Read the CI log of the build step
  to see a finding.
  The `begin` also imports the e2e coverage reports (#229): the C#
  `dotnet-coverage` sessions through `sonar.cs.cobertura.reportsPaths`, the
  browser `ui.lcov` through `sonar.javascript.lcov.reportPaths`. The Cobertura
  importer resolves each `<class filename>` as a real filesystem path on the
  analysis machine - dotnet-coverage writes the e2e image's build paths
  (`filename="/src/api/..."`, because the e2e target builds from /src), and
  relative paths - even correct module-relative ones - match nothing (verified
  against a local SonarQube: only absolute paths import; the scanner logs
  "Parsing the Cobertura report" even when it matches 0 files). ci.sh therefore
  rewrites the filenames to `${PWD}/api/...` (the analysis runs with the
  checkout as its base dir) when collecting the session reports. Do not route
  the C# hits through the lcov sensor instead: `sonar.javascript.lcov.reportPaths`
  only resolves JS/TS files, so the `.cs` `SF:` paths sit in its
  "Could not resolve N file paths" warning. The fixture recycles
  each scenario's dashboard per test class — except the basic scenario's, which is a collection fixture
  and stays up for the whole run — either way it is the compose down that
  flushes that collector session, so a shared Cobertura sink would keep only
  the last session's hits: the collector entrypoint (`e2e/coverage/
  collect.entrypoint.sh`, set as the ENTRYPOINT of the `e2e-runtime` target) stamps every
  collector run with its own file under the scenario's `coverage/` mount
  (`COVERAGE_OUTPUT=session-N.cobertura.xml` per fixture instance from
  `ScenarioEnvironment`, plus an epoch+pid suffix per run - a credential-rotation test
  restarts its dashboard with `ScenarioEnvironment.RestartDashboardAsync`, and a second
  collector run must neither overwrite the first run's report nor reuse its dotnet-coverage
  session id, which would leave the restarted run tracing nothing; the
  scenario compose files give the flush `stop_grace_period: 30s` because the
  default 10s is not enough on slow local filesystems), and ci.sh collects
  them all. Every scenario's dashboard has to mount that sink, including the eight
  whose boot this build refuses: a settings or credential refusal is a code path the
  suite exercises, and with no mount the collector's report dies with the container, so
  every message those scenarios assert measured as uncovered new code - that validator's
  101 new lines read 42% covered on one PR while the two scenarios naming those messages
  were passing. Measured on one tree, the only difference being those eight mounts: 79%
  new-code coverage without them, 86% with them, and the gate needs 80 (2026-12-20). A
  container that is not the scenario's dashboard can join the same measurement:
  `compose run --rm -T docker-ui --hash-password` reuses the service's image, entrypoint
  and sink, which is how the image's own password verbs are tested -
  `collect.entrypoint.sh` forwards the command's arguments for exactly that, and the
  release image's entrypoint takes them the same way; a collector entrypoint that
  swallowed them would make the two images disagree about one command.
  The build/CI helper scripts (`scripts/**`,
  `ui/scripts/**`: the icon importer, the Lighthouse summarizer) and the UI
  build/lint configs (`ui/eslint.config.mjs`, `ui/vite.config.ts`), and the e2e test project (`e2e/**`, the measurement apparatus - its own code no collector executes) are listed in
  `sonar.coverage.exclusions` - no scenario or browser can run them; they stay
  analyzed for issues. ci.sh also prints the gate's measured values - the org
  is now on the free OSS plan, which reads branch data through the Web API
  (on the regular Cloud Free plan every non-main-branch read is rejected:
  "Organization is not allowed to access data from non main branches" on measures, 403 on the
  branch gate), and such a rejected gate check is treated like that - a warning,
  not a failure. A gate that answers `NONE` with an empty `conditions` array is the other non-verdict: a scope's *first* analysis has no new-code baseline in front of it, so every new-code condition (the whole Sonar way gate) is unmeasurable and the API lists none; that analysis becomes the baseline, so the next one is gated normally and CI warns instead of failing (the first push to `main` read exactly this way). An analysis with no `sonar.branch.name` - which is what ci.sh sends for `main` - lands on whatever Sonar names the project's main branch, a label that is independent of the git branch name (this project's was created as `master` and has been renamed to `main`). On the OSS plan the values do print in the CI log; the plan is
  only selectable when creating an open-source organization ('Get SonarQube for
  OSS' in the signup), not from an existing Free org's plan page - SonarSource
  support can convert one. Self-hosting would not help either way: SonarQube
  Community Build is main-branch only too. The build job's
  checkout uses `fetch-depth: 0` so the scanner gets git blame and the main
  ref; a shallow clone makes every line count as new code and skews the
  gate. The project's Automatic Analysis must stay OFF (project Administration >
  Analysis Method) so the scanner owns all analysis: ci.sh treats a rejected
  upload as a failed prerequisite and exits 1, naming that setting when the
  refusal is the one SonarCloud answers while Automatic Analysis owns the
  project. A green build whose analysis never reached the server is worse than a
  red one - the quality gate would then read an older analysis and answer with
  numbers that are not this build's. The two tolerances that are *not* ours to
  fix stay: the plan's limit on non-main-branch reads (403, a warning) and a
  scope's first analysis, whose gate has no conditions to evaluate yet. Local
  runs without the token take the unchanged path. That one branch is the only
  part of the SonarQube window no token-less run reaches, so
  `ci/selftest-sonar-upload.sh` (run from `ci.sh`) stubs the scanner and runs the
  block taken out of `ci.sh` - a refused upload fails, the refusal names the
  setting, an accepted upload carries on to the gate.
- **A coverage report is either this run's, or its absence is named.** Two rules, both
  because a measurement that quietly produced nothing is worse than one that failed.
  *Nothing collected may be stale*: every path the analysis reads is cleared before the
  scenarios start - the scenario `coverage/` mounts always were, and now `e2e/coverage/api`,
  `e2e/coverage/assets`, the browser dumps and `ui.lcov` too. A stale file is
  indistinguishable from a fresh one in a log, and measured on one local tree the only
  `e2e/coverage/assets` present was from 2026-11-24 while that tree's own dumps named
  `index-CQZXimBC.js` from a December build, so nothing mapped: a bundle's name is its
  content hash, so a mismatch is the normal case, not a rare one.
  *A missing input fails the run*: after the suite `ci.sh` counts both inputs and prints the
  counts (`Coverage inputs: C# session reports=... with unresolved paths=... browser dumps=...
  ui.lcov=...`); a zero, or a collected report whose `<class filename>` still names the e2e
  image's `/src/api` build dir (the importer resolves real paths, so it matches none), is an
  ERROR, the Sonar upload is skipped, and the run ends red. The case this is for: run
  `51916579629` passed all 255 tests (`Skipped: 0`), and its `build` check was red on
  `ERROR: new_coverage = 78.2 (needs LT 80)` because no browser dump had been written and the
  whole UI was scored as uncovered - the only line naming that was `convert.mjs`'s note in
  the middle of the e2e output, and the gate's answer was a number nobody had measured.
  Related, for the same reason: a browser session that cannot arm or stop JavaScript coverage
  writes **no** dump (an empty file would be counted as coverage) and records the reason in
  `e2e/coverage/<scenario>/coverage-error.txt`, which the audit prints - that note is the only
  way that failure reaches a CI log, since the fixture logs it to xunit test output and a
  green run never prints test output. `convert.mjs` likewise writes no report rather than an
  empty one when no script maps to a `ui/src` file, and names the bundle names it could not
  resolve. `ci/selftest-coverage-inputs.sh` (run from `ci.sh`) tests the audit over fixture
  trees - complete, one half missing, present-but-unusable - because nothing in the e2e suite
  runs after the suite. It extracts that block between the audit's own marker comments and runs
  it under the shell options read out of `ci.sh`, never options copied into the test, and that
  second half is what the first version of the test was missing: the audit ended run
  `52080735054` with exit 1 and **no count printed at all**, because `grep -l` exits 1 when no
  file matches (which is the healthy case), under `set -euo pipefail` that is the pipeline's
  status, and under `set -e` that ends the run. The counts now carry `|| true` inside the
  command substitution, and with the block run under `-e` an audit that dies before it speaks
  fails the test. (A top-level `[[ -s file ]] && var=present` would *not* have ended the run -
  bash exempts every command but the last of an and list - so the `if` there is readability,
  not a fix.)
- **E2E: the browser coverage rides on the Playwright client's internals, and those move.**
  The .NET client has no coverage API, so `PageCoverageChannel` reaches the page object's internal
  `_channel` and sends `startJSCoverage`/`stopJSCoverage` through `Channel.CallAsync(string method,
  object params, TimeoutOptions)` — the call every generated client method funnels into. That seam,
  not the connection method, is what a call must go through: measured against the packages in the
  NuGet cache, 1.65 (`Microsoft.Playwright.Transport`) also had a generic
  `Task<T> Connection.SendMessageToServerAsync(ChannelOwner, string, Dictionary<string,object>, bool, TimeSpan?)`
  that answered with the reply's JSON, and 1.66 (internals renamed to `Microsoft.Playwright.Impl`)
  has no generic overload, asserts that the call runs on the connection's dispatcher thread, and
  validates every reply into a typed protocol object — so a reply is now written back out with the
  camelCase names the driver puts on the wire (`startOffset`/`endOffset`/`count`), which are the
  names `v8-to-istanbul` reads. The bridge stays best-effort on purpose: no test may depend on
  coverage. What is *not* best-effort is the measurement. Calling the old connection method is
  exactly what made the browser half of the coverage disappear for four days when `d84acb4` (#309)
  raised `Microsoft.Playwright` 1.65.1 → 1.66.1 — the local `*.v8.json` dumps stop there, every page
  logged one `NotSupportedException` into output nobody prints on a green run, and the Sonar new-code
  number fell with it (#313). The audit above is what turns that into a failed run rather than a
  statistic, and it is why the bridge may stay best-effort.
- **The workflows are source, and CI lints them.** `.github/workflows/workflows-lint.yml` is a
  one-job workflow: `zizmorcore/zizmor-action` over `.github/` — both workflows,
  `.github/actions/release-notes/action.yml` and `.github/dependabot.yml` are collected — and its
  SARIF goes to code scanning, so a wrong step is an annotation on the diff instead of a release
  job that fails after the decision it implements has been made. It triggers on `paths: .github/**`
  because nothing else can change its answer; its workflow-level `permissions` is `{}` and the job
  names the two it needs — `contents: read` to read the files, `security-events: write` for the
  SARIF, without which the findings are computed and thrown away. It is deliberately neither a git
  hook (never travels with a clone) nor a required check (a lint finding is advice about style and
  risk, not proof a build is broken). A red answer here does stop a beta, because `beta.yml` reads
  every check on a commit — a consequence of that gate, not the reason for this one. The action's
  own pin is also
  what pins the linter — the action's default `latest` resolves to a zizmor version baked into its
  own release, which zizmor counts as interior pinning (`unpinned-tools` stays quiet), so the linter
  moves exactly when dependabot moves that line and never underneath a build. Do not pass an offline
  mode: `ref-version-mismatch`, `known-vulnerable-actions`, `stale-action-refs`, `impostor-commit`
  and `ref-confusion` only run with the job's token, and those are the audits that keep the
  `@<sha> # vN` convention honest. What the tree looked like when the job was added is the record of
  what it is for: `artipacked` (every read-only checkout now sets `persist-credentials: false` —
  `ci.sh` touches no git remote, only `safe.directory`; the tag and release verbs are `gh api` calls,
  never pushes), `template-injection` (the notes path reaches `gh release create` as an env var, not
  expanded into a `run:` block), `self-repository` (`uses: $/.github/actions/release-notes`: GitHub's
  self-repository reference resolves at the running commit and needs no checkout. `actionlint` 1.7.12
  still rejects that syntax, zizmor asks for it — the runner is what decides, and a beta run of the
  same `$` reference is the check). Keeping the pins moving is `.github/dependabot.yml`'s job:
  `github-actions` plus the ecosystems that actually exist here (docker from the root, both npm
  manifests, both solutions' CPM files), weekly, with the 7-day `cooldown` zizmor's
  `dependabot-cooldown` asks for. Measured before committing: offline and online (with a token), that
  tree reports no findings — and nothing in an e2e scenario can, because no scenario runs a workflow.
- The published image runs as a non-root `dockerui` user (uid/gid 1000,
  created explicitly in the Dockerfile's `runtime-base` stage, which both image targets
  inherit). `/app`, the packaged
  `appsettings.json` and `/var/lib/dockerui` (the default `DataPath` - the session
  key ring and the credential-fingerprint key) are the paths owned by uid 1000.
  Creating that last one in the image is load-bearing: a named volume mounted at a
  path the image never had comes up root-owned, uid 1000 can write nothing in it,
  and an unwritable state directory is a boot error naming the path. Settings saves
  write their `.tmp` in the state directory and rewrite the settings file in place,
  so a read-only settings *directory* is not what a save needs - only the file
  itself - and a host-mounted `appsettings.json` must be owned by uid 1000 for
  in-place saves to work. e2e relies on `ci.sh` chown'ing the scenario
  `appsettings.json` files to 1000:1000 before the scenarios start (the CI
  runner's checkout is owned by uid 1001). The image grants no socket
  groups of its own: the compose files pass the daemon socket's gid to the
  dashboard via `group_add: ["${SOCKET_GROUP_GID:-0}"]` (0 covers Docker
  Desktop's `root:root` socket; where the socket's group has another gid —
  the `docker` group's gid is assigned dynamically, e.g. on GitHub
  runners — `ci.sh` detects it with `stat -c %g /var/run/docker.sock`).
- `DockerUIException` → 500, `DaemonUnavailableException` → 503,
  `NotFoundException` → 404, `ConflictException` → 409 (mapped in
  `api/Setup/ExceptionHandlerConfigurator.cs`); problems are RFC 9457
  `application/problem+json` with the human message in `detail`. A path under
  `EndpointsMapper.BasePathPrefix` that no endpoint matched is one of those problems too: the SPA
  fallback's first branch throws `ApiRouteNotFoundException`, so a script that typed `/api/…` wrong
  gets the same 404 document as any other missing resource instead of `index.html` with a 200. Only
  a path outside the prefix is the page — that is how a deep link survives a refresh. (Because a
  fallback matches every path, endpoint routing never answers 405 in this app; a wrong verb is
  answered as a route that is not there, and `UnmappedRouteTests` pins that rather than assuming it.)
- The SignalR hub is at `/api/apps/hub`; the vite dev proxy must forward
  web sockets (`ws: true`) for live updates in development.
- UI build output (`ui/dist`) is copied into the API image's `wwwroot`;
  `MapFallbackToFile("index.html")` serves the SPA for all non-`/api` routes.
- E2E: the suite builds `docker-ui-local:latest` only when that tag does not already hold the
  collector image, so re-run `docker build --target e2e-runtime -t docker-ui-local:latest .` after
  changing API/UI code, or the scenarios test the stale image. That image is built from the
  checkout, so what a dashboard run on the host left in `api/` would be baked into
  it: the web SDK treats `**/*.json` as content, and `api/DockerUI.Api.csproj` removes
  `appstate.json` and `data-protection/**` because a state file that arrives from the
  build stage is root-owned, so the container's uid 1000 can never write it again
  (every verb that remembers something answers 500) and its `KnownApps` would pre-seed
  the scenario's baseline with the build machine's stacks. Individual tests can be run
  with `dotnet e2e/bin/Debug/net11.0/E2E.dll -method <Class.Method>` (the
  scenario fixture still brings up the full basic environment).
- E2E: the browser fixture launches the locally installed Chrome
  (`Channel = "chrome"`) so Playwright never downloads browsers (the Playwright
  CDN stalls on some networks; `Dockerfile.ci` therefore installs
  `google-chrome-stable` and the Docker CLI instead). The suite must be run via
  the built test dll (xunit v3 in-process runner): `dotnet test` fails to
  discover xunit v3 tests on this machine's SDK. CI runs the suite inside the
  `Dockerfile.ci` container with the runner's Docker socket mounted and
  `--network host` (the scenarios publish ports on the runner's localhost, one per
  scenario from 5010 up - the wiki's Development page lists the block). The
  checkout is mounted onto its own path (`-w` +
  `-v ws:ws`): the scenario compose files bind-mount `./appsettings.json`,
  and the daemon resolves that source on its own host, so the client's and
  the daemon's view of the path must be identical. The dashboard lists every
  compose project on the machine, so scenarios assert on their own apps, not
  the full card list.
 - E2E: a scenario's `appsettings.json` is bind-mounted and the dashboard
   **rewrites it while the scenario runs** (the order it was asked to keep,
   per-card entries, the shortcuts it was given), so a finished or interrupted run
   leaves that fixture modified. What the dashboard *observed* is never in it: that is
   `appstate.json`, inside the container or in its state volume, so a test that wants the
   newness baseline or the discovered cards to start from nothing deletes that file
   (`ScenarioEnvironment.DeleteAppStateAsync`) rather than editing the settings. `git checkout --
   e2e/scenarios/<name>/appsettings.json` before the next run: one run's leftover
   override - an explicit empty `Icon`, a pinned order, a hidden card - reads as a
   regression in the tests that follow, and the file they fail on is not the one
   under review. `lighthouse/appsettings.json` is the same kind of fixture. Two
   directions to read carefully: a baseline you edited for the feature under review
   is not run output, and restoring it ships a file the build refuses to boot; and
   when the settings *format* changes, sweep every tracked one
   (`git ls-files | grep appsettings.json`), because a committed fixture is
   hand-written and nothing rewrites it into the new shape. Both halves of that
   fired on 2026-12-20: the settings scenario's fixture was left a card-name-keyed
   map (its dashboard refused to boot - six failures), and the lighthouse fixture
   carried a committed `KnownApps` baseline naming one card by bare name, which the
   card-key validator refuses - failing the Lighthouse stage while all 134 e2e
   tests passed. A committed fixture therefore holds no derived state: the first
   observation is the baseline, so a scenario that wants no `New` badges needs no
   `KnownApps` in its file either.
 - E2E: the basic scenario's environment is a **collection** fixture, not a class one:
   one dashboard and its demo stacks for the whole run, because a dozen test classes
   talk to that same card list, and bringing the environment up per class is the slowest
   thing in the suite (#255). Sharing it is only safe while no test leaves the dashboard
   changed for the next one, so every basic-scenario class implements `IAsyncLifetime`
   and returns the settings file to the text the environment was brought up with
   (`ScenarioStateGuard.ResetAsync`) — a restored file is not yet a restored dashboard,
   so it waits until `GET api/settings` answers with the baseline document again. Keep a
   test's own inline restore when the test is *about* persistence: the guard is the net for
   the test that never reached its cleanup, not a replacement for that assertion. Two
   consequences of a longer-lived container: `appstate.json` now accumulates across
   classes, so a test that wants an empty `KnownApps` baseline still calls
   `DeleteAppStateAsync`; and a stack one test leaves stopped is still stopped for the
   classes that follow, so a card-state test restarts what it stopped.
 - E2E: a scenario's named volumes (`state-path-data`, `state-path-no-tmp`) are **not** removed by the
   fixture's teardown — `compose down` without `-v` leaves them, by design, because the point of the
   state-directory scenarios is a volume that survives a container. So a file inside one is a fixture no
   one wrote: a key ring from a run four days earlier satisfies "the ring holds a key" while this boot
   stored nothing, and that is exactly how the first version of that assertion passed on a tree that never
   wrote a key at all (measured). A test that asks whether *this* boot wrote something clears the
   directory first (`ScenarioEnvironment.ClearDashboardDirectoryAsync`) and restarts the dashboard;
   `docker volume rm <project>_<volume>` is the bigger hammer, and it hides which of the two facts the
   test needs.
 - E2E: a logs dialog renders through a terminal, and xterm's DOM renderer puts only the rows of its
   **viewport** in the DOM. A test that asserts an older line of a long log is then asserting what a
   viewport shows, not what the read returned: read the view's text (`LogsDialog.WaitForViewTextAsync`
   + `LogsDialog.NewestShownLine`) and assert on its newest part, or type the line into the search field and assert
   what that answer says - which is what a person does to find an old line. `basic/stacks/ticker-stack`
   is the fixture that makes a byte-bounded, redraw-only log deterministic: 20000 frames of
   `ESC[2K` + `tick-<i>` + CR with no newline, then it exits - so its log is one line over the byte cap
   and the terminal shows `tick-19999` alone. The escape comes *before* the frame on purpose: a program
   that erased after each frame would leave its line blank on screen, which is what a TTY really shows
   (measured) and would make the fixture assert nothing.
 - E2E: a card's menu is not readable straight after an action that card started. The monitor broadcasts
   the new state over the hub **before the browser's own start/stop call has answered**, so for a moment the
   card shows the new state *and* keeps its items disabled (`isBusy`) - correct for a person, who must not
   start what is already being started, a timeout for a test, because a click on a disabled item waits and a
   right-click while a menu is open is answered by that menu. Go idle first
   (`AppsPage.WaitForCardIdleAsync`) and close a menu you opened (`AppsPage.CloseMenuAsync`) before touching
   the card again. `A_card_keeps_its_menu_disabled_while_its_action_is_still_in_flight` is that window made
   on purpose - it stops the card from outside the browser and answers the page's own request only after the
   push has arrived - so the guard has a test, and every idle wait in the suite has a reason to point at.
 - E2E: a test never spells out a scenario's file path. The settings file is read and written
   through `ScenarioEnvironment.ReadSettingsAsync` / `ReadSettingsDocumentAsync` /
   `WriteSettingsAsync`, the state file through `ReadAppStateAsync` / `AppStateFilePath` — both
   resolve from the scenario the test was given, while a hand-written
   `Paths.CombineE2e("scenarios/<other>/appsettings.json")` inside a test class is how a test
   ends up reading the fixture of the scenario it was copied from. Looking an entry up in either
   file is `ScenarioSettingsJson.Records` / `EntryFor`: the per-card lists have the same shape in
   both files (#269), only the section around them differs.
 - E2E: a test asks the dashboard through `e2e/Api/ScenarioApiClient` — every route it calls is a named
   method that takes a **card key** (`StartAppAsync(cardKey)`, `SetAppSettingsAsync(cardKey, jsonBody)`), and a
   rejected request is asserted as the answer it is: `ReadProblemAsync` gives status, type URI, detail and
   `instance` from the RFC 9457 document. A hand-built `new Uri(baseUrl, "api/…")` inside a test class is how
   one guard ends up asserted three different ways, and it is what broke when card keys moved from path
   segments to `?app=` values. Bodies are sent as JSON text on purpose — the case under test is often one no
   UI can produce (an empty list, a name that is only spaces, a body that is not JSON). The auth and
   health endpoints are the client's known gap: they need a cookie container, which is a decision about the
   auth scenarios, not a route to paste in.
 - E2E: a Playwright wait is not an assertion, and Sonar's `S2699` ("add at least one assertion to this test
   case") says so. Answer that rule by asserting the claim the waits only imply, never by restating a wait as
   a `Should()`: what a poll observed *while* it waited — `WaitForConfiguredSubnetAsync` returns the values it
   saw, which is how a settings file this build cannot read is shown never to have been answered rather than
   merely to have recovered — or the status the page's own next same-origin request gets over the session a
   login form just created (`ScenarioApiClient.SettingsRoute` spells that route once, for both callers).
 - E2E kubernetes scenario: the fixture creates a kind cluster
   (`e2e/Environments/KubernetesCluster.cs`, cluster `dockerui-e2e-k8s`) before
   the dashboard boots, applies `e2e/scenarios/kubernetes/workloads.yaml`
   (deployment + NodePort service, stateful set, daemon set, unpullable and
   crash-looping deployments, a standalone pod) and exports the kubeconfig.
   The container-side copy (`kubeconfig.container.yaml`, gitignored) rewrites
   the API server to `https://dockerui-e2e-k8s-control-plane:6443` — the
   dashboard joins kind's Docker network only (compose `networks: [kind]`,
   external; deliberately no project network — a multi-homed container can
   black-hole its own traffic), and the name is a serving cert SAN
   (`kind-config.yaml` pins it via a kubeadm
   patch). Do not route through the host instead: kind publishes the API-server
   port on the loopback interface only (on Linux), so `host.docker.internal`
   gets connection-refused from other containers. NodePort 30080 is
   host-published so card urls resolve. The
   suite needs `kind` + `kubectl` in PATH: `Dockerfile.ci` installs pinned
   copies (the cluster containers land on the mounted daemon); running the
   k8s scenario on the host would need them installed there. A stopped
   standalone pod's card disappears (the deleted pod has no object to list),
   unlike stopped workloads which stay as scale-0 cards.

## Workflow
Commit on `dev` → push `dev` → open (or update) the `dev` → `main` PR.

When creating or updating the `dev` → `main` PR:
1. Run `git fetch origin main` first
2. Compare `origin/main..dev` to identify only the actual new changes.
3. Check if a PR already exists (`gh pr list --repo michaeltg17/docker-ui --head dev --state open`).
4. If none exists, create one with title and description summarizing the changes.
5. If one exists, update its title and description to reflect the actual current diff.

## PR description format (it becomes the release notes)

Use `.github/PULL_REQUEST_TEMPLATE.md`: `## Changes` first, then `## Why`,
`## Verification`, `## Docs`. That first section is not prose for the reviewer — the
release job and the beta job copy it **verbatim** into the GitHub Release notes
(`.github/actions/release-notes`). Write those bullets for the person running the
dashboard ("a stack that is removed and redeployed keeps its color"), not for the diff
("`AssembleApp` now calls `IconHue`"). A description with no `## Changes` heading is
published whole and the job warns about it, so in a release PR that heading is not
optional.

## Releases and beta builds

- The product version is `<Version>` in `api/DockerUI.Api.csproj`, and it is the **only** place the
  version is written. Do not restate it in a workflow, a docs page or a build arg: the
  release job greps that file, the image takes the same value from it, and the release tag
  is `v<version>`.
- **Bumping `<Version>` is the release decision**, and it is made by the PR that should ship.
  Merging it to `main` publishes `v<version>`: the image is tagged `<version>` and `latest`, and
  a GitHub Release is created from the merged PR's `## Changes` section. A merge that does not
  bump it moves `latest` and creates **no** release. Never bump the version during a development
  cycle — if the work is not ready to release, use a beta instead.
- **There are no sha tags.** Since the version exists, a merge is no longer published as
  `:d426518`: what ships is `:<version>` (a release), `:<version>-beta.N` (a beta) and `:latest`
  (whatever `main` last did). A build you cannot name is a build you cannot decide about, and the
  commit is still identified exactly — the release page carries the **digest**-pinned reference
  (`ghcr.io/…@sha256:…`), which is what an operator keeps when "the same bytes next month" matters.
- **No release assets, on purpose.** keepassxc-mcp attaches one binary per platform because a
  terminal app *is* its binaries; this project's artifact is the OCI image in GHCR, and GHCR is
  not the release's asset list. What the release page must therefore carry is the `## Pull`
  section — the tag to type and the digest to pin — which `.github/actions/release-notes` writes
  from the build step's `digest` output. Do not add a fake tarball to make the page look complete.
- To put unmerged work on a real machine, publish a **beta** instead of merging:
  `git push origin dev:beta` (works from any branch, and works before `beta.yml` exists on
  the default branch), or `gh workflow run beta.yml --ref dev` once it does. It refuses unless
  the `build` job succeeded on that exact commit **and no check on it is red** — a red
  GitGuardian or quality-gate check is somebody saying something is wrong, and the answer is to
  fix it or mark it a false positive at the source (the argon2 test vectors are tagged false
  positives in GitGuardian for exactly that reason), never to skip the check here. It then
  reserves the tag `v<version>-beta.N` *before* building anything (creating the ref is the
  free-name probe — GitHub reserves deleted release tag names forever), and publishes
  `ghcr.io/michaeltg17/docker-ui:<version>-beta.N` built with exactly that version
  (`Dockerfile`'s `ARG VERSION` exists for this one case) plus a GitHub *prerelease* with the
  same notes contract. `latest` and the version tags are untouched, so a deployment opts in by
  pinning that single tag — say so in the deployment's own notes, since a beta pin is not a
  release pin. The running app reports its own version (`api/Setup/ProductVersion.cs` →
  `GET api/settings` → the dashboard menu shows `Version …`), which is how a beta pin is
  checked without going to the daemon.
- A failed beta run keeps its reserved tag, and deleting a beta tag burns its name forever:
  never delete a beta of the current or next version, only prereleases of versions strictly
  older than the newest stable release.
- `Dockerfile.e2e` is gone: one `Dockerfile` builds both images. `runtime` is the last stage, so
  it is the default target — what a bare `docker build .` and the product command in `Commands`
  produce — and the test image is `--target e2e-runtime`, which the fixture names
  (`ScenarioEnvironment.EnsureDashboardImageAsync`) and the three workflow build steps name as
  `target: runtime` for the shipped one. A target is always named where an image is *built for a
  purpose*: which stage happens to be last is not a contract anyone should depend on. The two
  runtime targets repeat one pair of `COPY`s (the API output and the UI output) and one ownership
  `RUN` on purpose: the UI stage they copy from is the only difference between the images, and
  moving those into the shared base would leave the test image carrying the shipped one's
  `wwwroot`. Everything that must agree — base images, the curl layer, the uid-1000 user,
  `/var/lib/dockerui`, `EXPOSE`, the healthcheck — is written once, in `runtime-base`.
  Measured on one tree (both old files built first as a baseline): the app bytes are identical —
  same 455 files under `/app` with the same sha256 content, same ownership of `/app`,
  `appsettings.json` and `/var/lib/dockerui`, and the image config (`Entrypoint`, `Env`, `User`,
  `ExposedPorts`, `Healthcheck`) compares equal for both images. The cost is one extra layer per
  image (+4.6 kB, because the ownership `chown` is now a layer after the `COPY`s instead of part of
  the user layer) and the gain is that the two images share three more rootfs layers than the
  two files did — which is the drift the issue was about: `/app/coverage` and the
  `DOTNET_COVERAGE_*` variables existed in one file only.
- The `e2e-runtime` target and `Dockerfile.ci` never pass a version: they are not shipped, and a
  version on a test image would be a second number to keep honest.
- `ci/selftest-release-shell.sh` (run from `ci.sh`) tests the shell these two flows are made of —
  the version grep, the next-beta-number arithmetic, the check-run gate's jq, the `## Changes`
  extraction and the `${VERSION:+…}` expansion. Extend it when any of them changes; a mistake
  there otherwise surfaces on `main`, with an image half-pushed.

## Automatic dev cycle

Applies only when the user asks to start the automatic dev cycle.

- The task board is
  https://github.com/users/michaeltg17/projects/8/views/1.
- Tasks ready for start developing are the ones in the `ready` column;
  never pick ones in the backlog. Ignore any task assigned to
  `michaeltg17`. Only pick unassigned tasks not in the backlog column.
- Start one task at a time. Move a card to `In progress` only at the moment its
  implementation starts, never while scouting or batching cards: what that column
  states is which cards are actually being developed, which is a claim about the work,
  not a headcount. More than one card may sit there when implementation has genuinely
  begun on each — a change left half-migrated is one such case, a second card picked
  up while the first waits on something is another. What stays forbidden is a card
  moved there because it was picked: scouting, batching and "planned next" belong in
  `Ready`. If a picked task turns out to be blocked or is deferred before its work
  starts, leave (or move it back to) `Ready` instead of `In progress`.
- Do the work, then commit and push on `dev` and open/update the
  `dev` → `main` PR, following the `## Workflow` instructions above.
- A task counts as finished when it is committed, pushed, the PR is
  updated, and the e2e tests pass in CI. If the GitHub CI run is
  cancelled or stuck, do not wait for it: validate locally that CI
  passes by running the `Dockerfile.ci` container (it executes
  `ci.sh`: API Release build, UI lint/type check/build, and the full
  e2e suite against the local Docker daemon), then treat the task as
  done and go to the next one.
- Never ask the user questions during the cycle. If clarification or a
  decision is needed, move the card to `In review`, assign it to
  `michaeltg17`, leave a comment on the task describing the open question,
  and continue with the next eligible task.
- On finish, move the card to `Done`. If the work needs user review,
  move it to `In review` instead, assign it to `michaeltg17`, and leave a
  comment on the task describing what was done and what to review.
- Card operations (list / move / assign / comment) are provided by the
  `github-projects` skill — load it when starting the cycle.
- Then pick the next eligible task from the `ready` column and repeat;
  stop and report a summary when no eligible tasks remain.
