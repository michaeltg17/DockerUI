using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace E2E.Environments;

/// <summary>
/// Brings a scenario's environment up (building the DockerUI image on first use, starting
/// the demo stacks and the dashboard, applying the per-scenario tweaks) and tears it down
/// afterwards. Safe to construct in parallel: bring-up and tear-down are serialized per
/// scenario, and the image build is serialized globally.
/// </summary>
public class ScenarioEnvironment(Scenario Scenario) : IAsyncLifetime
{
    const int ReadyTimeoutSeconds = 300;

    /// <summary>How long a scenario whose dashboard is expected to exit at boot is given to do it.</summary>
    const int DashboardStateTimeoutSeconds = 120;

    const string DashboardService = "docker-ui";

    const string Ipv4LoopbackHost = "127.0.0.1";

    static readonly ConcurrentDictionary<string, SemaphoreSlim> ScenarioLocks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Per-scenario counter naming each dashboard container's Cobertura sink
    /// (session-N.cobertura.xml). Test classes recycle their scenario's container
    /// (compose down after each class flushes that collector session), so every
    /// session needs its own file or the last container would overwrite the
    /// earlier sessions' hits. Incremented under the scenario's bring-up lock.
    /// </summary>
    static readonly ConcurrentDictionary<string, int> CoverageSessions = new(StringComparer.OrdinalIgnoreCase);

    static readonly SemaphoreSlim ImageBuildLock = new(1, 1);

    public Uri BaseUrl => Scenario.BaseUrl;

    /// <summary>The scenario's name (drives the per-scenario coverage output directories).</summary>
    public string ScenarioName => Scenario.Name;

    /// <summary>The dashboard's compose directory (its appsettings.json and demo stacks live there).</summary>
    public string DashboardDirectory => Scenario.DashboardDirectory;

    /// <summary>
    /// The settings file this scenario's dashboard runs with — the fixture in the scenario's own
    /// directory, bind-mounted into the container. Every scenario has exactly one, so a test that
    /// wants to know what the dashboard stored asks for this instead of spelling the path out: the
    /// path it derives is the one the dashboard was started with, and a test that guesses usually
    /// guesses the scenario it was copied from.
    /// </summary>
    public string SettingsFilePath => Path.Combine(DashboardDirectory, "appsettings.json");

    /// <summary>
    /// The current text of that settings file — for asserting what a write stored (a key, a value)
    /// and what it did not store. The dashboard writes this file in place, so reading it is reading
    /// what the running instance believes.
    /// </summary>
    public Task<string> ReadSettingsAsync(CancellationToken cancellationToken = default) =>
        File.ReadAllTextAsync(SettingsFilePath, cancellationToken);

    /// <summary>
    /// The same file parsed, for a test that looks up a per-card entry by its card key — see
    /// <see cref="ScenarioSettingsJson"/> for why those sections are lists rather than objects.
    /// </summary>
    public async Task<JsonDocument> ReadSettingsDocumentAsync(CancellationToken cancellationToken = default) =>
        JsonDocument.Parse(await ReadSettingsAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Writes this scenario's settings file: how a test reaches a state the interface cannot produce
    /// (a truncated file, an entry written by hand). The dashboard owns this file at runtime and
    /// reloads it on every change, so a test that writes it restores it afterwards.
    /// </summary>
    public Task WriteSettingsAsync(string content, CancellationToken cancellationToken = default) =>
        File.WriteAllTextAsync(SettingsFilePath, content, cancellationToken);

    /// <summary>
    /// The settings text this scenario's dashboard was brought up with, recorded after bring-up. A
    /// scenario's settings file is a fixture tracked in git, and an environment shared by a whole run
    /// must not carry one test's leftovers into the next - so this is what
    /// <see cref="E2E.Tests.Basic.ScenarioStateGuard"/> returns it to. Recorded rather than re-read from
    /// git, because the text the dashboard started with is the state its answers match.
    /// </summary>
    public string BaselineSettingsText { get; private set; } = string.Empty;

    /// <summary>The dashboard service's container logs since the given instant (per-test diagnostics).</summary>
    public Task<DockerResult> GetDashboardLogsSinceAsync(
        DateTimeOffset sinceUtc,
        CancellationToken cancellationToken = default)
    {
        // One-second margin absorbs host/container clock skew in the daemon's --since filter.
        const int SinceMarginSeconds = 1;
        var since = (sinceUtc.ToUnixTimeSeconds() - SinceMarginSeconds).ToString(CultureInfo.InvariantCulture);

        return DockerCli.RunAsync(
            Scenario.DashboardDirectory,
            ["compose", "logs", "--no-color", "--since", since, DashboardService],
            cancellationToken);
    }

    public async ValueTask InitializeAsync()
    {
        await using var _ = await AcquireScenarioLockAsync(Scenario.Name);
        await EnsureDashboardImageAsync();
        await BringUpAsync(Scenario, CoverageOutput);

        // Recorded after bring-up and before any test runs: this is the state the dashboard's own
        // answers match, and the state a shared environment is expected to keep.
        BaselineSettingsText = await File.ReadAllTextAsync(SettingsFilePath, CancellationToken.None).ConfigureAwait(false);

        if (Scenario.ExpectReady)
            await RecordAnsweredBaselineAsync(CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// A hook for a scenario whose tests need to know what its dashboard answered before any of them
    /// ran, as opposed to what its settings file says. Called once, after the dashboard is ready.
    /// </summary>
    protected virtual Task RecordAnsweredBaselineAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Restarts the scenario's dashboard in place ('compose restart'): the same container, so its
    /// writable layer - the session signing key and the data-protection key ring - survives and only
    /// the boot runs again. That is the distinction the credential-rotation test needs: a recreate
    /// would drop those files too, and its failure would say nothing about the credential.
    /// </summary>
    public async Task RestartDashboardAsync(CancellationToken cancellationToken = default)
    {
        await using var _ = await AcquireScenarioLockAsync(Scenario.Name);

        await DockerCli.EnsureSucceededAsync(
            Scenario.DashboardDirectory,
            ["compose", "restart", "docker-ui"],
            cancellationToken);

        if (Scenario.ExpectReady)
            await WaitUntilReadyAsync(Scenario);
    }

    /// <summary>
    /// Waits until the dashboard's container reaches the given state ('exited' for a scenario
    /// meant to fail at boot) and returns its id. '-a' is what makes a container that exited
    /// during the boot still show up.
    /// </summary>
    public async Task<string> WaitUntilDashboardStateAsync(
        string expectedState,
        int timeoutSeconds = DashboardStateTimeoutSeconds,
        CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        var lastState = "no container listed";

        while (true)
        {
            var listing = await DockerCli.RunAsync(
                Scenario.DashboardDirectory,
                ["compose", "ps", "-aq", DashboardService],
                cancellationToken);

            var containerId = listing.StandardOutput.Trim();

            if (containerId.Length > 0)
            {
                var inspect = await DockerCli.RunAsync(
                    Paths.RepoRoot,
                    ["inspect", "--format", "{{.State.Status}}", containerId],
                    cancellationToken);

                lastState = inspect.StandardOutput.Trim();
                if (inspect.Succeeded && lastState == expectedState)
                    return containerId;
            }

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException(
                    $"The '{Scenario.Name}' dashboard stayed in state '{lastState}' instead of '{expectedState}' within {timeoutSeconds}s.");

            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }
    }

    /// <summary>The dashboard's logs (stdout and stderr together) - what a boot failure is read from.</summary>
    public async Task<string> GetDashboardLogTextAsync(CancellationToken cancellationToken = default)
    {
        var logs = await DockerCli.RunAsync(
            Scenario.DashboardDirectory,
            ["compose", "logs", "--no-color", DashboardService],
            cancellationToken);

        return logs.StandardOutput + logs.StandardError;
    }

    /// <summary>
    /// Reads a file from inside the running dashboard container, or <c>null</c> when it is not
    /// there. The files the dashboard writes itself - the app state, the session key ring - live
    /// in its state directory, which is inside the container (or in a volume), so asking the
    /// container is the only way to see whether a write happened where it was told to.
    /// </summary>
    public async Task<string?> ReadDashboardFileAsync(string containerPath, CancellationToken cancellationToken = default)
    {
        var result = await DockerCli.RunAsync(
            Scenario.DashboardDirectory,
            ["compose", "exec", "-T", DashboardService, "cat", containerPath],
            cancellationToken);

        return result.Succeeded ? result.StandardOutput : null;
    }

    /// <summary>
    /// Lists a directory inside the running dashboard container, one entry per line, or
    /// <c>null</c> when the directory does not exist.
    /// </summary>
    public async Task<IReadOnlyList<string>?> ListDashboardDirectoryAsync(string containerPath, CancellationToken cancellationToken = default)
    {
        var result = await DockerCli.RunAsync(
            Scenario.DashboardDirectory,
            ["compose", "exec", "-T", DashboardService, "ls", "-1", containerPath],
            cancellationToken);

        return result.Succeeded
            ? result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : null;
    }

    /// <summary>
    /// The name the dashboard's own record is written under - the same constant the api's
    /// <c>AppStateStore</c> writes. The e2e project does not reference the api assembly, so the name is
    /// repeated here rather than imported; a test that asks for a different file is asking the wrong
    /// question.
    /// </summary>
    const string AppStateFileName = "appstate.json";

    /// <summary>The settings section every dashboard setting (including 'DataPath') is filed under.</summary>
    const string DockerUiSection = "DockerUI";

    /// <summary>The directory the dashboard keeps its own files in when the settings do not say otherwise.</summary>
    const string DefaultStateDirectory = "/app";

    /// <summary>
    /// The container path of the app-state file this scenario's dashboard writes, resolved the way the
    /// dashboard resolves it at boot: 'DockerUI:DataPath' from the scenario's own appsettings.json
    /// (a relative value is taken under the application directory), and that directory's default when
    /// the setting is absent. Read from the fixture instead of being written out per test, because a
    /// scenario that moved its state directory is testing exactly that setting.
    /// </summary>
    public string AppStateFilePath
    {
        get
        {
            var fixture = Path.Combine(DashboardDirectory, "appsettings.json");

            var configured = File.Exists(fixture)
                ? JsonNode.Parse(File.ReadAllText(fixture))?[DockerUiSection]?["DataPath"]?.GetValue<string>()
                : null;

            // Container paths are POSIX: joining with Path.Combine would use the host's separators.
            var directory = string.IsNullOrWhiteSpace(configured)
                ? DefaultStateDirectory
                : configured.StartsWith('/', StringComparison.Ordinal)
                    ? configured.TrimEnd('/')
                    : $"{DefaultStateDirectory}/{configured.TrimEnd('/')}";

            return $"{directory}/{AppStateFileName}";
        }
    }

    /// <summary>
    /// Reads the running dashboard's app-state file, or <c>null</c> when it has not written one yet:
    /// what the dashboard observed (the card baseline, a pod's spec snapshot), as opposed to what its
    /// settings say.
    /// </summary>
    public Task<string?> ReadAppStateAsync(CancellationToken cancellationToken = default) =>
        ReadDashboardFileAsync(AppStateFilePath, cancellationToken);

    /// <summary>
    /// Deletes the app-state file inside the running dashboard - the reset a test reaches for when it
    /// needs the dashboard to observe its apps from scratch, since the first observation is the
    /// baseline. The next poll writes the file again.
    /// </summary>
    public async Task DeleteAppStateAsync(CancellationToken cancellationToken = default)
    {
        await DockerCli.EnsureSucceededAsync(
            Scenario.DashboardDirectory,
            ["compose", "exec", "-T", DashboardService, "rm", "-f", AppStateFilePath],
            cancellationToken);
    }

    /// <summary>
    /// Removes everything in a directory the dashboard writes inside its own container and recreates
    /// the (now empty) directory. A scenario's named volume outlives <c>compose down</c>, so an
    /// assertion that only reads such a directory can be satisfied by a file an earlier run left
    /// there; a test that asks whether this boot writes something has to start from nothing. The
    /// <c>rm -rf</c> then <c>mkdir -p</c> pair rather than a glob: an unmatched glob is an error from
    /// <c>rm</c>, and the directory being empty is a normal case here.
    /// </summary>
    public async Task ClearDashboardDirectoryAsync(string containerPath, CancellationToken cancellationToken = default)
    {
        await DockerCli.EnsureSucceededAsync(
            Scenario.DashboardDirectory,
            ["compose", "exec", "-T", DashboardService, "sh", "-c",
                $"rm -rf '{containerPath}' && mkdir -p '{containerPath}'"],
            cancellationToken);
    }

    /// <summary>The Cobertura sink this instance's dashboard container writes on stop.</summary>
    string CoverageOutput { get; } = $"session-{CoverageSessions.AddOrUpdate(Scenario.Name, 1, static (_, n) => n + 1)}.cobertura.xml";

#pragma warning disable CA1816 // Fixture without a finalizer; disposal is driven by the test runner.
    public async ValueTask DisposeAsync()
    {
        await using var _ = await AcquireScenarioLockAsync(Scenario.Name);
        await SafeTearDownAsync(Scenario);
    }
#pragma warning restore CA1816

    static async Task<ScenarioLock> AcquireScenarioLockAsync(string scenarioName)
    {
        var semaphore = ScenarioLocks.GetOrAdd(scenarioName, _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync();
        return new ScenarioLock(semaphore);
    }

    /// <summary>
    /// The entrypoint only the e2e target has. The tag alone does not say which target built
    /// it - one Dockerfile now has two, and `docker build -t docker-ui-local:latest .` is a
    /// command a person types from the docs - so a tag holding the shipped image would be
    /// reused and every scenario's coverage report would die with its container. Asking the
    /// image what it runs is the check that cannot be wrong about that.
    /// </summary>
    const string CollectorEntrypoint = "/opt/collect.entrypoint.sh";

    static async Task EnsureDashboardImageAsync()
    {
        await ImageBuildLock.WaitAsync();

        try
        {
            var result = await DockerCli.RunAsync(
                Paths.RepoRoot,
                ["image", "inspect", "--format", "{{json .Config.Entrypoint}}", Paths.DashboardImageTag]);
            if (result.Succeeded && result.StandardOutput.Contains(CollectorEntrypoint, StringComparison.Ordinal))
                return;

            // The e2e variant of the image (source-mapped UI, coverage-collector
            // entrypoint) is what the scenarios must run: the second target of the one
            // root Dockerfile, named here because a default target is a thing that can
            // change under a caller that never asked for it.
            await DockerCli.EnsureSucceededAsync(Paths.RepoRoot, ["build", "--target", "e2e-runtime", "-t", Paths.DashboardImageTag, "."]);
        }
        finally
        {
            ImageBuildLock.Release();
        }
    }

    static async Task BringUpAsync(Scenario scenario, string coverageOutput)
    {
        if (scenario.PrepareAsync is { } prepare)
            await prepare(scenario, CancellationToken.None);

        foreach (var stackDirectory in scenario.StackDirectories)
            await DockerCli.EnsureSucceededAsync(stackDirectory, ["compose", "up", "-d"]);

        // The dashboard runs under the coverage collector: name its sink so this
        // container's session is a file of its own (see CoverageSessions).
        await DockerCli.EnsureSucceededAsync(
            scenario.DashboardDirectory,
            ["compose", "up", "-d"],
            new Dictionary<string, string> { ["COVERAGE_OUTPUT"] = coverageOutput });

        if (scenario.SetupAsync is { } setup)
            await setup(scenario, CancellationToken.None);

        if (scenario.ExpectReady)
            await WaitUntilReadyAsync(scenario);
    }

    static async Task SafeTearDownAsync(Scenario scenario)
    {
        try
        {
            await DockerCli.RunAsync(scenario.DashboardDirectory, ["compose", "down", "--remove-orphans"]);

            foreach (var stackDirectory in scenario.StackDirectories.Reverse())
                await DockerCli.RunAsync(stackDirectory, ["compose", "down", "--remove-orphans"]);

            if (scenario.CleanupAsync is { } cleanup)
                await cleanup(scenario, CancellationToken.None);
        }
#pragma warning disable CA1031 // A teardown failure must not mask the test outcome; report and move on.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            await Console.Error.WriteLineAsync($"Failed to tear down the '{scenario.Name}' environment: {exception.Message}");
        }
    }

    static async Task WaitUntilReadyAsync(Scenario scenario)
    {
        // Bounded connect per address, and IPv4 first for 'localhost' urls: once an
        // IPv6 bridge (kind's) joins the VM, the published port's IPv6 form can
        // black-hole - .NET resolves ::1 before 127.0.0.1 and the request dies
        // before it would fall back to the working address.
        using var handler = new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(3) };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        var probeUrls = BuildProbeUrls(scenario.BaseUrl);
        var deadline = DateTime.UtcNow.AddSeconds(ReadyTimeoutSeconds);
        var lastFailure = "no attempt made";

        while (true)
        {
            foreach (var probeUrl in probeUrls)
            {
                try
                {
                    using var response = await client.GetAsync(probeUrl);
                    if (response.StatusCode == HttpStatusCode.OK)
                        return;

                    lastFailure = $"{probeUrl} answered {(int)response.StatusCode}";
                }
                catch (HttpRequestException exception)
                {
                    // The dashboard is not up yet; keep waiting.
                    lastFailure = $"{probeUrl} request failed: {exception.Message}";
                }
                catch (TaskCanceledException exception)
                {
                    // The request timed out; the dashboard is probably still starting up.
                    lastFailure = $"{probeUrl} request timed out: {exception.Message}";
                }
            }

            if (DateTime.UtcNow >= deadline)
            {
                // A broken bring-up must be diagnosable in the CI log: include the
                // dashboard's container logs and the last failed probe in the failure.
                var logs = await DockerCli.RunAsync(
                    scenario.DashboardDirectory,
                    ["compose", "logs", "--no-color", DashboardService]);

                throw new TimeoutException(
                    $"The dashboard at {scenario.BaseUrl} did not become ready within {ReadyTimeoutSeconds}s; last probe: {lastFailure}.\n" +
                    $"--- dashboard logs ---\n{logs.StandardOutput}{logs.StandardError}");
            }

            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }

    static IReadOnlyList<Uri> BuildProbeUrls(Uri baseUrl)
    {
        var healthUrl = new Uri(baseUrl, "/health/live");
        var isLocalhost = string.Equals(healthUrl.Host, "localhost", StringComparison.OrdinalIgnoreCase);
        IReadOnlyList<Uri> probeUrls = isLocalhost
            ? [new UriBuilder(healthUrl) { Host = Ipv4LoopbackHost }.Uri, healthUrl]
            : [healthUrl];
        return probeUrls;
    }

    sealed class ScenarioLock(SemaphoreSlim semaphore) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            semaphore.Release();
            return ValueTask.CompletedTask;
        }
    }
}
