# .NET

Scope: .NET repositories I own; forks and upstream copies are out of scope (see [core.md](core.md)). App or
library — each rule states the cost it accepts, because a rule with no cost is a preference and gets
re-litigated per project.

## 1. The API is the process boundary

For an executable, nothing is outside the program except a process boundary, and C# visibility follows that line
rather than leading it. The boundary has three surfaces:

- the **argv verbs** the operator or a script runs,
- the **protocol surface** — for an MCP server the tool list, for an HTTP service the endpoints — whatever
  answers from outside the process,
- the **keys a human types** at a console the program owns.

A type on none of those three is an implementation detail and is `internal`. A public type outside them is a
hole in this rule, not a style preference.

Library exception, stated so it is not guessed: for a NuGet library the public types **are** the contract, so
they stay public — this rule asks which surface is the contract, not that everything be hidden. That distinction
is not only a convention: **CA1515** ("types can be made internal") fires only in an application assembly, and a
`Library` project reports nothing for it.

A fact worth knowing before arguing about the visibility change, reproducible in a scratch project with
`AnalysisMode=AllEnabledByDefault` and `Nullable=enable`: making a type `internal` also silences **CA1062** ("in
externally visible method … validate parameter"), and `[assembly: InternalsVisibleTo("…")]` **does not bring
either rule back** — the analyzer still treats the type as not externally visible. So one visibility change
removes both finding families, and the argument for untestable null-guards on internal types disappears rather
than being exempted.

**Local (DockerUI).** CA1515 is on for the API assembly: it named four types (`AppKey.DockerTargetKind`,
`AppKey.DockerTarget`, `AppKey.KubernetesTarget`, `Hue`) and they are `internal`. `AppKey` itself was already
internal - a card-key grammar is an implementation detail, not a contract - which is the outcome this section
asks for. The analyzer is a floor, not the rule: it named four of that assembly's public types, and §1's own
question (which of the rest sit on no endpoint, no settings section and no host surface?) stays open work here.

The test project is the one place this tree does not follow §1, and its runner decides the surface: `xUnit1000`
refuses an internal test class ("Test classes must be public", measured in a scratch project), and C# then
requires every fixture and page-object type a public test class names in a constructor or member to be public
too (`CS0051`/`CS0053`, reported the first time they were made internal). So CA1515 is off for `e2e/**.cs`, with
that reason written where the exemption is. Nothing about §2 changes: the suite still holds no unit tests of
internals and no `InternalsVisibleTo` anywhere in the tree.

## 2. Tests are e2e: no mocks, no unit tests of internals, no `InternalsVisibleTo`

Behaviour is asserted **only** through the surfaces in §1 — a real process, real argv, real stdio JSON-RPC or
HTTP, real files on disk, a real database, real child processes. No mock or stub frameworks, no fake
repositories, no test that calls an internal method to check it.

**`InternalsVisibleTo` is forbidden.** It is the escape hatch that lets a unit test of an internal exist, which
is exactly what this rule excludes. If you reach for it, one of two things is true, and both are fixed in the
test: the assertion belongs on a surface a caller can reach, so move the test there; or it does not, and then it
is not a promise the program makes, so the test is deleted. If a type cannot be made internal because a test
needs it public, the test is wrong.

Read the rule from the **boundary**, not from the size of the test. If the parser is public — it is the
library's API — then feeding it real input and asserting what it returns *is* the end-to-end flow: that is
exactly how a third party crosses the boundary, and it involves no mock of anything. What the rule excludes is
substituting your own collaborator: a fake store standing in for the store your code reads. For an executable,
the same small test on a parser that happens to be internal runs through the verb or tool that calls it, because
that is where the input actually arrives.

What this costs, accepted on purpose:

- **The test project keeps its own small helpers** for what production code already does — invoking an external
  CLI, resolving a config path, parsing a command's output. That duplication is the price of not reaching into
  `src/`, and it is cheap.
- **Wire-format renames fail at runtime, not at build time.** A test that composes a JSON request instead of
  constructing the internal wire type discovers a renamed field as a refusal from the program, not as a compile
  error. Later and louder is acceptable; a compile error is not the only good answer.
- **A test that checks a limit checks the number a user sees**, not the code constant (`400`, not
  `Protocol.Limit`). Deliberate: a constant may change without a build failure, and what must not change silently
  is what the user observes.

One platform-bound fact, because it decides how a keystroke is tested: a child's `Console.IsInputRedirected`
follows its **real stdin handle**, so no in-process fake reaches a `Console.ReadKey` branch. A prompt a human
answers by typing is only testable through a real pseudo-terminal that launches the real executable. On a
Windows *desktop* host, writing 0x03 into a ConPTY may reach the child as neither a key nor a console signal
while a CI runner's ConPTY delivers it — so a skip of that kind names the **host**, never the platform.

## 3. Narrating a test body: `//Given` → `//When` → one `//Then:` per checked claim

Every test body is narrated in one dialect, so a failing test can be scanned rather than read. `//Given` sets up
the state, `//When` performs the one action, and each independently checked claim starts its own labelled
`//Then:` group:

```csharp
[Fact]
public async Task DeleteWithoutPermission_RefusesAndNamesTheMissingPermission()
{
    //Given a running server, one item that exists, and a caller that may read but not delete
    using var api = await TestServer.CreateAsync(itemPath: "/reports/q4", role: "reader");

    //When that caller asks for the delete
    var response = await api.DeleteAsync("/reports/q4");

    //Then: the refusal names the permission that is missing, not a missing item
    response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    (await response.Content.ReadAsStringAsync()).Should().Contain("'delete' required");

    //Then: and the item is still there, so a refusal changed nothing
    (await api.GetAsync("/reports/q4")).StatusCode.Should().Be(HttpStatusCode.OK);

    //Then: the attempt is still logged, because a refusal is an event the owner can audit
    (await api.LogLinesAsync()).Should().Contain(line => line.Contains("denied"));
}
```

The rules that make the dialect worth having:

- **One `//When`.** The action under test is one action; a test that performs two is two tests.
- **A block that checks three things is three `//Then:` groups.** The label is what a reader scanning a failure
  is looking for, and it is what makes a twenty-assertion test reviewable at all.
- **A marker's line never carries two phases.** Text may follow a marker on the same line, and it should say
  *why* the fact is worth holding and not only what it checks — but the next phase starts on a new marker.
- **`// and:` and `// but` are prose continuations inside a group**, never phase markers: a new claim gets a new
  `//Then:`.
- **Spacing follows the code.** One blank line separates a group from what comes before it; the marker itself sits
  directly on the line it describes.
- **No phase to name, no marker.** A probe or a guard gets nothing rather than a decorative `//When` that repeats
  the method name.

Why the rule is written out here instead of pointed at an example file: a convention nobody can point at gets
re-invented per file — the first attempt at this one copied a reference it misread, and the very next commit
invented a second dialect. The example above is the reference.

**Local (DockerUI).** Two things here differ, and both are decisions about this suite rather than slips. The
spelling carries a space after the slashes and a colon on both phase markers - `// Given`, `// When: <what is
asked>`, `// Then: <what that answer must be>`: 964 marker lines across 39 of the 41 files under `e2e/Tests/`
already say it that way, and renaming them is a diff that buys nothing. And one test body may carry several When/Then
pairs where the rule above allows one `//When` - a scenario asked of one long-lived dashboard often needs two
act-and-answer rounds around an arrangement that costs minutes to build (a kind cluster, a scenario's settings
file), and splitting those rounds into two tests would rebuild the arrangement and lose the claim that the second
observation belongs to the first.

What the section is for is held. A second `// When:` marks a second round against the same state, never an
unrelated action; every independently checked claim still starts its own `// Then:`; no marker decorates a probe
or repeats the method name. A bare `// Given` names an existence claim - what the test relies on - rather than
setup code, which is why an arrangement no test may skip belongs in a helper and not behind a marker -
`CardStateTests.WaitUntilCardStateAsync` is that shape: it polls the app list until a card reports the state,
and its timeout names the state that never arrived. The rules and their reasons live in `AGENTS.md` §Code
standards, which is where this suite's rules are kept.
## 4. Layout: `src/` and `tests/`

```
repo/
  .gitattributes                 # line endings decided by the repo, not by the clone (git.md §1)
  Directory.Build.props          # shared compiler + analyzer settings, both projects
  Directory.Packages.props       # every package version, once
  global.json                    # SDK version pinned (rollForward: disable)
  src/
    <Project>/<Project>.csproj   # the product
  tests/
    <Project>.Tests/             # real-dependency tests only
```

`<Project>.Tests` is an ordinary project reference to the product assembly — the test project may *reference* it,
it just may not reach past its public surface. Anything a test needs that production code does not need (a CLI
invoker, a path resolver, a pseudo-terminal harness, a fixture builder) lives in `tests/`, not in `src/`.

**Local (DockerUI).** The directories are `api/`, `ui/`, `e2e/` rather than `src/` and `tests/`, and there are
two products rather than one. The reason is the shape of this product: a .NET API that serves a built SPA, plus a
suite that is not part of the shipped artifact - and those directory names are what the Dockerfile stages, `ci.sh`,
the coverage report paths, the wiki and the release's version grep all say. A rename is a large diff that changes
no behaviour, so it is not done. The rest of the tree above is the shape this repository uses: `.gitattributes`,
`global.json` and `Directory.Build.props` at the repository root, each found by a walk up from the project (§6
records what was measured about that lookup), and one `Directory.Packages.props` per solution instead of one at the
root - each is the manifest of one restore graph, and `.github/dependabot.yml` points a NuGet ecosystem at each
solution directory, which is the thing that keeps both lists current. What that costs, stated rather than hidden:
one id (`Serilog`) appears in both files with the same value, so raising it is two edits, and that is the one part
of "one source of truth per number" this shape does not give.

`e2e/` reaches the product only over HTTP and through a browser: it holds no project reference to the API
assembly. §4 allows the test project to reference the product and only forbids reaching past its public surface;
not referencing it at all is §2's rule with one way fewer to break it, and it is why a helper the suite needs
(a compose runner, a page object, a settings-file reader) lives in `e2e/` and nowhere else.
## 5. `Directory.Build.props` — required

The compiler and analyzer stance for the whole tree, in one file, so no csproj carries its own version of it:

```xml
<Project>
  <PropertyGroup>
    <AnalysisLevel>latest</AnalysisLevel>
    <AnalysisMode>AllEnabledByDefault</AnalysisMode>
    <EnforceCodeAnalysisInBuild>true</EnforceCodeAnalysisInBuild>
    <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>
```

Two rules about it:

- **Each finding is decided per rule id in `.editorconfig`, never by category.** Microsoft and third-party
  analyzer packages use the same category names (`Design`, `Usage`, `Style`, `Naming`), so a category switch
  silences both sets at once and hides the difference. Every exemption carries a one-line reason a reader can
  check.
- **`TreatWarningsAsErrors` is turned on only once the tree is clean, and "clean" is verified with a forced
  rebuild.** An up-to-date tree built with `dotnet build -c Release` reports `0 Warning(s)` while
  `dotnet build -c Release -t:Rebuild` on that same tree reports the real count: analyzers speak when a project
  compiles, and CI compiles from scratch. Any claim that a tree is warning-free, and any verification step that
  says `dotnet build`, must say `-t:Rebuild` (or `dotnet clean` first).

**Local (DockerUI).** One root file now; before these specs were adopted, `api/Directory.Build.props` and
`e2e/Directory.Build.props` carried the same list of properties apart from one, which is exactly the drift this
section exists to prevent. Measured that the walk-up lookup really serves both projects:
`dotnet msbuild <csproj> -getProperty:DirectoryBuildPropsPath` names the root file from `api/` and from `e2e/`,
and both solutions build at 0 warnings with `-t:Rebuild` after the merge (a clean restore of the e2e solution with
the product's transitive-pinning property on reports no advisory, so the shared stance costs nothing there).

On the second rule: the `-t:Rebuild` form is written into the `Commands` section of `AGENTS.md`, and the
warning-free claim in this repository's commit messages is asked that way. `ci.sh` does not pass the flag and does
not need to - its container compiles a checkout nothing has built, so every project compiles and every analyzer
speaks. The other half of that story stays where it is written in `AGENTS.md`: the Sonar S-rules come from
analyzers that only `sonarscanner begin` injects, so no plain local build shows them, forced rebuild or not.
## 6. `Directory.Packages.props` — required (central package management)

Package versions live here and nowhere else; a csproj never carries a `Version=` attribute:

```xml
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
    <CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>
  </PropertyGroup>
  <ItemGroup>
    <PackageVersion Include="Microsoft.NET.Test.Sdk" Version="18.12.0" />
    <PackageVersion Include="xunit.v3" Version="4.0.3" />
    <PackageVersion Include="AwesomeAssertions" Version="9.6.0" />
    <!-- an analyzer is a build-time dependency: the version lives here, PrivateAssets stays in the csproj -->
    <PackageVersion Include="Meziantou.Analyzer" Version="3.0.353" />
  </ItemGroup>
</Project>
```

One source of truth per number, same family as pinning the SDK in `global.json` with
`"rollForward": "disable"`: a version bump is one edit in one commit, and a machine missing that SDK fails
loudly instead of quietly compiling with a compiler no other leg of the build uses.

**Local (DockerUI), the SDK pin.** The pin exists (`11.0.100`) but rolls forward with `latestFeature`, not
`disable`, and it asks for the *floor* rather than the exact compiler. Measured reason, on one day in December
2026: this machine has three SDKs installed (9.0.200, 10.0.405, 11.0.101), while every leg that compiles C# - the
`api-build` and `coverage-tool` stages of `Dockerfile` and the whole of `Dockerfile.ci` - runs on the floating
`mcr.microsoft.com/dotnet/sdk:11.0` tag, which then held 11.0.100 (`dotnet --version` inside that image). One
exact number cannot name both, and that tag moves on its own schedule, so a `disable` pin would be a second
number to keep honest: the thing this rule exists to prevent. What the rule is for is kept in full - a machine or
an image with no 11.0 SDK stops with "A compatible .NET SDK was not found", naming the file (measured with a
`99.0.100` request, both on this machine and inside the image).

The file sits at the repository root because that is where those builds are invoked: the SDK resolves
`global.json` from the *current working directory* upwards, not from the project file's folder. So a file under
`api/` pinned only a build started inside `api/` (measured: a root-invoked build ignores it, even with an
impossible version in it), and the image stage had to `COPY` it to its stage root to get the effect at all. With
the pin at the root, a build started inside `api/` is still covered - measured, it names the root file - and the
test-runner setting the old file carried moved with it, since the same walk-up lookup reads that.
