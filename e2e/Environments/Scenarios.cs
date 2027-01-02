namespace E2E.Environments;

/// <summary>
/// The environments the suite runs against. Each scenario brings up its own DockerUI
/// instance (different settings, different port) plus the demo stacks it should display.
/// </summary>
public static class Scenarios
{
    /// <summary>
    /// Default settings. Covers every app state (running, stopped, and the transitioning state a
    /// health check inside its start period holds a service in), the problem states
    /// (crashed, crash-looping, unhealthy, failed start, never started, paused), a standalone
    /// container, icon resolution by stack name, search, the right-click action menu,
    /// state transitions, and opening apps.
    /// </summary>
    public static readonly Scenario Basic = new()
    {
        Name = "basic",
        BaseUrl = new Uri("http://localhost:5010"),
        Dashboard = "scenarios/basic",
        Stacks =
        [
            "scenarios/basic/stacks/web-stack",
            "scenarios/basic/stacks/solo-stack",
            "scenarios/basic/stacks/restart-stack",
            "scenarios/basic/stacks/stopped-stack",
            "scenarios/basic/stacks/start-stack",
            "scenarios/basic/stacks/partial-stack",
            "scenarios/basic/stacks/crash-stack",
            "scenarios/basic/stacks/warm-stack",
            "scenarios/basic/stacks/wavelog",
            "scenarios/basic/stacks/adguard",
            "scenarios/basic/stacks/ticker-stack",
        ],
        SetupAsync = async (_, cancellationToken) =>
        {
            await DockerCli.EnsureSucceededAsync(Paths.CombineE2e("scenarios/basic/stacks/stopped-stack"), ["compose", "stop"], cancellationToken);
            await DockerCli.EnsureSucceededAsync(Paths.CombineE2e("scenarios/basic/stacks/start-stack"), ["compose", "stop"], cancellationToken);

            // Leave one container of the partial stack stopped.
            await DockerCli.EnsureSucceededAsync(Paths.CombineE2e("scenarios/basic/stacks/partial-stack"), ["compose", "stop", "two"], cancellationToken);

            // Containers without compose labels show up as standalone apps named after the container.
            await DockerCli.RunAsync(Paths.RepoRoot, ["rm", "-f", "e2e-standalone"], cancellationToken);
            await DockerCli.EnsureSucceededAsync(
                Paths.RepoRoot,
                ["run", "-d", "--name", "e2e-standalone", "busybox:1.36", "sleep", "3600"],
                cancellationToken);

            // A failed start attempt leaves the container 'created' with the failure exit code,
            // so the command is expected to fail and is run without the success assertion.
            await DockerCli.RunAsync(Paths.RepoRoot, ["rm", "-f", "e2e-failed-start"], cancellationToken);
            await DockerCli.RunAsync(
                Paths.RepoRoot,
                ["run", "-d", "--name", "e2e-failed-start", "busybox:1.36", "/nonexistent"],
                cancellationToken);

            // A container that was created but never started: no exit code yet.
            await DockerCli.RunAsync(Paths.RepoRoot, ["rm", "-f", "e2e-never-started"], cancellationToken);
            await DockerCli.EnsureSucceededAsync(
                Paths.RepoRoot,
                ["create", "--name", "e2e-never-started", "busybox:1.36", "sleep", "3600"],
                cancellationToken);

            // A paused container: stopped on purpose, so it shows no problem.
            await DockerCli.RunAsync(Paths.RepoRoot, ["rm", "-f", "e2e-paused"], cancellationToken);
            await DockerCli.EnsureSucceededAsync(
                Paths.RepoRoot,
                ["run", "-d", "--name", "e2e-paused", "busybox:1.36", "sleep", "3600"],
                cancellationToken);
            await DockerCli.EnsureSucceededAsync(Paths.RepoRoot, ["pause", "e2e-paused"], cancellationToken);
        },
        CleanupAsync = async (_, cancellationToken) =>
        {
            foreach (var name in new[] { "e2e-standalone", "e2e-failed-start", "e2e-never-started", "e2e-paused" })
                await DockerCli.RunAsync(Paths.RepoRoot, ["rm", "-f", name], cancellationToken);
        },
    };

    /// <summary>
    /// Per-app settings: hidden apps, custom order, the Icons image mapping, the
    /// dockerui.icon container label, and per-app Url/Icon overrides.
    /// </summary>
    public static readonly Scenario Settings = new()
    {
        Name = "settings",
        BaseUrl = new Uri("http://localhost:5011"),
        Dashboard = "scenarios/settings",
        Stacks =
        [
            "scenarios/settings/stacks/alpha",
            "scenarios/settings/stacks/beta",
            "scenarios/settings/stacks/gamma",
            "scenarios/settings/stacks/DockerUI",
            "scenarios/settings/stacks/custom",
        ],
    };

    /// <summary>Docker socket pointed at a path that does not exist; the UI must fail gracefully.</summary>
    public static readonly Scenario Error = new()
    {
        Name = "error",
        BaseUrl = new Uri("http://localhost:5012"),
        Dashboard = "scenarios/error",
    };

    /// <summary>
    /// On-demand LAN discovery: the dashboard and a demo web service share a private /28, so
    /// the subnet scan finds the service, adds it as a 'lan' shortcut, and enriches it.
    /// </summary>
    public static readonly Scenario Lan = new()
    {
        Name = "lan",
        BaseUrl = new Uri("http://localhost:5013"),
        Dashboard = "scenarios/lan",
    };

    /// <summary>Read-only settings file; the dashboard must fail to boot with a clear error.</summary>
    public static readonly Scenario ReadOnlySettings = new()
    {
        Name = "readonly-settings",
        BaseUrl = new Uri("http://localhost:5014"),
        Dashboard = "scenarios/readonly-settings",
        ExpectReady = false,
    };

    /// <summary>
    /// A credential supplied as a hash file: the deployment holds no password, only a PHC string,
    /// and sign-ins are checked against it exactly as written - which is what lets a ConfigMap or
    /// a gitops value carry one. This scenario carries the whole signed-in contract (the closed
    /// surface, the login page, the status endpoint, rotation), because it is the only dashboard
    /// with a credential this build can start. The sign-in budget is raised here because several
    /// tests in it sign in, and a rate limit is not what they are testing (the auth-rate-limited
    /// scenario covers that).
    /// </summary>
    public static readonly Scenario AuthHashFile = new()
    {
        Name = "auth-hash-file",
        BaseUrl = new Uri("http://localhost:5018"),
        Dashboard = "scenarios/auth-hash-file",
    };

    /// <summary>'Mode: Open' next to a credential; the dashboard must refuse to start on the contradiction.</summary>
    public static readonly Scenario AuthOpenWithCredential = new()
    {
        Name = "auth-open-with-credential",
        BaseUrl = new Uri("http://localhost:5019"),
        Dashboard = "scenarios/auth-open-with-credential",
        ExpectReady = false,
    };

    /// <summary>'Mode: Password' with no credential; the closed default must fail the boot, not open the door.</summary>
    public static readonly Scenario AuthWithoutCredential = new()
    {
        Name = "auth-without-credential",
        BaseUrl = new Uri("http://localhost:5020"),
        Dashboard = "scenarios/auth-without-credential",
        ExpectReady = false,
    };

    /// <summary>A hash file whose work factor is below the accepted floor; the boot must refuse it.</summary>
    public static readonly Scenario AuthWeakHash = new()
    {
        Name = "auth-weak-hash",
        BaseUrl = new Uri("http://localhost:5021"),
        Dashboard = "scenarios/auth-weak-hash",
        ExpectReady = false,
    };

    /// <summary>
    /// The sign-in route's attempt limit ('MaxLoginAttemptsPerWindow: 2'): a password is a
    /// brute-force target, so the route stops answering after a bounded number of attempts per
    /// client. The limit is low here because it is what this scenario tests; the scenarios that
    /// sign in repeatedly either raise it (auth-hash-file) or stay far under the default.
    /// </summary>
    public static readonly Scenario AuthRateLimited = new()
    {
        Name = "auth-rate-limited",
        BaseUrl = new Uri("http://localhost:5022"),
        Dashboard = "scenarios/auth-rate-limited",
    };

    /// <summary>
    /// A settings file written by an older build: every per-card section is keyed by bare app
    /// name instead of card key. This build addresses cards by key, so the boot must refuse it
    /// and name the entries and the grammar - a silently ignored section would drop the user's
    /// hidden cards, order and colors without a word.
    /// </summary>
    public static readonly Scenario LegacyCardNames = new()
    {
        Name = "legacy-card-names",
        BaseUrl = new Uri("http://localhost:5023"),
        Dashboard = "scenarios/legacy-card-names",
        ExpectReady = false,
    };

    /// <summary>
    /// A settings file in the current shape whose entries are wrong: an entry with no key, a card
    /// named by app name, two entries for one card, a hue out of range, an empty service name. Each
    /// is a setting that would otherwise be read as nothing or applied to the wrong card, so the boot
    /// refuses the file and names the entry and what to write instead.
    /// </summary>
    public static readonly Scenario BrokenCardSettings = new()
    {
        Name = "broken-card-settings",
        BaseUrl = new Uri("http://localhost:5024"),
        Dashboard = "scenarios/broken-card-settings",
        ExpectReady = false,
    };

    /// <summary>
    /// A deployment that names its state directory: 'DataPath' points at a volume the image
    /// pre-creates, so the session key ring and the app state live there instead of next to the
    /// application. The volume is the point - it is what survives a recreate. One demo stack is up
    /// so the split between the two files has something to be seen in: the stack is a card the
    /// dashboard only ever observes, and hiding it is the one thing its operator may choose.
    /// </summary>
    public static readonly Scenario StatePath = new()
    {
        Name = "state-path",
        BaseUrl = new Uri("http://localhost:5025"),
        Dashboard = "scenarios/state-path",
        Stacks = ["scenarios/state-path/stacks/observed-stack"],
    };

    /// <summary>
    /// The same setting naming a directory the dashboard's user cannot write into - a volume that
    /// was never chowned, a path that does not exist and cannot be created. The state files are
    /// what the dashboard's continuity is made of, so an unwritable one is a boot error naming the
    /// path, not a session that quietly stops lasting.
    /// </summary>
    public static readonly Scenario StatePathUnwritable = new()
    {
        Name = "state-path-unwritable",
        BaseUrl = new Uri("http://localhost:5026"),
        Dashboard = "scenarios/state-path-unwritable",
        ExpectReady = false,
    };

    /// <summary>
    /// The state directory configured twice - in the settings file and as an environment variable -
    /// with two different values. Which one wins is a detail of the configuration system, and a
    /// mount that satisfies it is invisible in the file, so the boot refuses the pair.
    /// </summary>
    public static readonly Scenario StatePathConflict = new()
    {
        Name = "state-path-conflict",
        BaseUrl = new Uri("http://localhost:5027"),
        Dashboard = "scenarios/state-path-conflict",
        ExpectReady = false,
    };

    /// <summary>
    /// The key ring's own directory inside a writable state directory, mounted read-only. The
    /// state directory's own guard passes, the settings file is writable, and the one write that
    /// keeps a person signed in across a restart cannot happen. A key data protection cannot
    /// store is a log line, not an error, so this build answers it at the boot with the directory
    /// named.
    /// </summary>
    public static readonly Scenario StatePathRingUnwritable = new()
    {
        Name = "state-path-ring-unwritable",
        BaseUrl = new Uri("http://localhost:5028"),
        Dashboard = "scenarios/state-path-ring-unwritable",
        ExpectReady = false,
    };

    /// <summary>
    /// The Kubernetes runtime: a kind cluster with demo workloads (deployment with a
    /// NodePort service, stateful set, daemon set, an unstartable deployment and a
    /// standalone pod), watched through the kubeconfig exported by the fixture.
    /// </summary>
    public static readonly Scenario Kubernetes = new()
    {
        Name = "kubernetes",
        BaseUrl = new Uri("http://localhost:5016"),
        Dashboard = "scenarios/kubernetes",
        PrepareAsync = (scenario, token) => KubernetesCluster.CreateAndSeedAsync(token),
        CleanupAsync = (scenario, token) => KubernetesCluster.DeleteAsync(token),
    };

    public static IReadOnlyList<Scenario> All { get; } =
        [
            Basic, Settings, Error, Lan, ReadOnlySettings, LegacyCardNames, BrokenCardSettings,
            StatePath, StatePathUnwritable, StatePathConflict, StatePathRingUnwritable,
            AuthHashFile, AuthOpenWithCredential, AuthWithoutCredential,
            AuthWeakHash, AuthRateLimited, Kubernetes,
        ];
}
