using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using System.Text.Json;
using Xunit;

namespace E2E.Tests.Kubernetes;

/// <summary>
/// End-to-end tests against a DockerUI instance whose backend is a kind cluster: workload
/// cards (deployment, stateful set, daemon set), the pod problem states, node-port urls,
/// and the start/stop/restart semantics (scale, stop marker, rollout annotation,
/// standalone-pod snapshot).
/// </summary>
[Trait("Scenario", "kubernetes")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class KubernetesScenarioTests(KubernetesEnvironment environment, BrowserFixture browser) : IClassFixture<KubernetesEnvironment>
{
    static string ScenarioDirectory => Paths.CombineE2e("scenarios", "kubernetes");

    [Fact]
    public async Task Workloads_and_standalone_pods_appear_as_cards_with_their_state()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        await apps.WaitForStateAsync("k8s-web", AppsPage.RunningState);
        await apps.WaitForStateAsync("k8s-store", AppsPage.RunningState);
        await apps.WaitForStateAsync("k8s-agent", AppsPage.RunningState);
        await apps.WaitForStateAsync("k8s-standalone", AppsPage.RunningState);

        // Then: every kind of workload is a card, carrying the state the cluster reports
        // Those waits read a card's state element; this reads the card itself. A workload that
        // the runtime knows about but never puts on the board would pass the waits and be useless.
        var titles = await apps.CardNamesAsync();
        titles.Should().Contain("k8s-web", "because a deployment's card is what the operator clicks")
            .And.Contain("k8s-store", "because so is a stateful set's")
            .And.Contain("k8s-agent", "because so is a daemon set's")
            .And.Contain("k8s-standalone", "because so is a standalone pod's, which no workload owns");

        // Then: a pod that never schedules and a container that exits are badged as problems
        // The image that can never be pulled keeps its pod pending; the container that
        // exits right away shows a crash problem - 'Crash-looping' while the kubelet is
        // in backoff, 'Crashed (exit code N)' in the window right after an exit, so the
        // assertion matches the common 'Crash' prefix of both.
        await apps.WaitForProblemBadgeAsync("k8s-broken", "Pending");
        await apps.WaitForProblemBadgeAsync("k8s-crash", "Crash");
    }

    [Fact]
    public async Task The_same_workload_name_in_two_namespaces_stays_two_cards()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;

        const string workload = "k8s-dup";
        const string defaultKey = "Kubernetes:default:Deployment:k8s-dup";
        const string otherKey = "Kubernetes:e2e-two:Deployment:k8s-dup";

        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // Then: both cards are on the grid, each labelled with its namespace
        // Two workloads, one name: the namespace is part of the card's identity, so neither
        // card stands in for the other and the grid labels both with the key that separates them.
        await apps.WaitForCardTitlesAsync(workload, 2);
        await apps.WaitForStateByKeyAsync(defaultKey, AppsPage.RunningState);
        await apps.WaitForStateByKeyAsync(otherKey, AppsPage.RunningState);

        var subtitles = await apps.CardKeyLabelsAsync();
        subtitles.Should().Contain(defaultKey, "because a title alone would not say which namespace this card controls")
            .And.Contain(otherKey, "because the other card says the same for its namespace");

        // The subtitle is written for a person: it names the namespace, which is the only
        // thing distinguishing the two.
        (await apps.CardKeyTextAsync(otherKey))
            .Should().Contain("e2e-two", "because the namespace is what tells these two cards apart");
        (await apps.CardKeyTextAsync(defaultKey))
            .Should().Contain("default", "because the other card names its own namespace");

        // When: one of the two is stopped through its key
        // Acting on one key reaches only that namespace's deployment; the other keeps its pods
        // and its replica count, which is what #267 lost when the identity was the bare name.
        (await PostAppActionAsync($"api/apps/stop?app={Uri.EscapeDataString(otherKey)}", cancellationToken))
            .EnsureSuccessStatusCode();

        // Then: only that namespace's deployment is scaled down
        await apps.WaitForStateByKeyAsync(otherKey, AppsPage.StoppedState);
        (await GetFieldAsync("deployment", workload, "spec.replicas", cancellationToken, "e2e-two"))
            .Should().Be("0", "because the stopped card's deployment is the one that was scaled down");
        (await GetFieldAsync("deployment", workload, "spec.replicas", cancellationToken, "default"))
            .Should().Be("1", "because the other namespace's deployment is a separate workload");
        await apps.WaitForStateByKeyAsync(defaultKey, AppsPage.RunningState);

        (await PostAppActionAsync($"api/apps/start?app={Uri.EscapeDataString(otherKey)}", cancellationToken))
            .EnsureSuccessStatusCode();
        await apps.WaitForStateByKeyAsync(otherKey, AppsPage.RunningState);
    }

    /// <summary>
    /// What the second half of that pair is for: every per-card setting addresses one namespace. A name
    /// the two workloads share cannot carry a display name, a hidden state or a place in the order, so
    /// each of those is filed under the key - and the file ends up with one entry per namespace for what
    /// reads as one workload name everywhere else.
    /// </summary>
    [Fact]
    public async Task A_card_setting_names_one_namespace_of_a_shared_workload_name()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;

        const string defaultKey = "Kubernetes:default:Deployment:k8s-dup";
        const string otherKey = "Kubernetes:e2e-two:Deployment:k8s-dup";

        using var client = new ScenarioApiClient(environment);

        try
        {
            // When: one of the two is named and hidden through its key
            using var renamed = await client.SetAppSettingsAsync(otherKey, """{"displayName":"second namespace"}""", cancellationToken);
            renamed.EnsureSuccessStatusCode();
            using var hidden = await client.SetAppVisibilityAsync(otherKey, """{"hidden":true}""", cancellationToken);
            hidden.EnsureSuccessStatusCode();

            // Then: the api keeps the two cards apart, and only the one asked about changed
            // The dashboard's own answer keeps the two apart: the card that was named and hidden is the
            // one that was asked about, and its namesake stays on the grid under its own title.
            var cards = await client.GetAppsAsync(cancellationToken);
            FindCard(cards, defaultKey).GetProperty("displayName").GetString().Should().Be("k8s-dup",
                "because nothing was asked of this namespace's card, so it keeps the name the workload publishes");

            var hiddenCards = await client.GetHiddenAppsAsync(cancellationToken);
            FindCard(hiddenCards, otherKey).GetProperty("displayName").GetString().Should().Be("second namespace",
                "because the name and the hidden state belong to the one key they were written for");

            // Then: the settings file holds one entry, for that namespace only
            // The file behind those answers: one entry for one namespace, and nothing written about the
            // other - a name-keyed file could not hold two entries for one workload name.
            using var settings = await environment.ReadSettingsDocumentAsync(cancellationToken);
            var entry = ScenarioSettingsJson.EntryFor(settings.RootElement, "Apps", otherKey);
            entry.GetProperty("Name").GetString().Should().Be("second namespace",
                "because a card's title is a setting of its key");
            entry.GetProperty("Hidden").GetBoolean().Should().BeTrue("because hiding that card is its own setting");
            ScenarioSettingsJson.Records(settings.RootElement, "Apps")
                .Select(card => card.GetProperty("Key").GetString())
                .Should().NotContain(defaultKey, "because the other namespace's card was never addressed");

            // When: the two are put in an order
            // The order list is a list of keys for the same reason: two same-named workloads can be put
            // in either order, which is what a list of names could not say.
            using var ordered = await client.SetAppOrderAsync(
                $$"""{"order":["{{otherKey}}","{{defaultKey}}"]}""", cancellationToken);
            ordered.EnsureSuccessStatusCode();

            // Then: the file keeps that order as the two keys
            using var orderedSettings = await environment.ReadSettingsDocumentAsync(cancellationToken);
            string[] expectedOrder = [otherKey, defaultKey];
            orderedSettings.RootElement.GetProperty("DockerUI").GetProperty("Order")
                .EnumerateArray().Select(key => key.GetString())
                .Should().Equal(expectedOrder, "because the order says which of the two comes first");
        }
        finally
        {
            using var clearName = await client.SetAppSettingsAsync(otherKey, """{"displayName":null}""", cancellationToken);
            using var shown = await client.SetAppVisibilityAsync(otherKey, """{"hidden":false}""", cancellationToken);
            using var clearOrder = await client.SetAppOrderAsync("""{"order":[]}""", cancellationToken);
        }
    }

    /// <summary>
    /// One card of an app list, found by its key. A name would not identify one of these two, which is
    /// the point of the test that asks for it.
    /// </summary>
    static JsonElement FindCard(JsonElement cards, string key)
    {
        var card = cards
            .EnumerateArray()
            .FirstOrDefault(candidate => string.Equals(candidate.GetProperty("key").GetString(), key, StringComparison.Ordinal));

        return card.ValueKind == JsonValueKind.Undefined
            ? throw new InvalidOperationException($"The card '{key}' was not in the app list.")
            : card;
    }

    [Fact]
    public async Task NodePort_service_gives_the_workload_card_a_url()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("k8s-web", AppsPage.RunningState);

        // When: the workload card is clicked
        var openedPage = await apps.Page.RunAndWaitForPopupAsync(() => apps.Card("k8s-web").ClickAsync());

        // Then: the page opens on the service's node port
        await openedPage.WaitForLoadStateAsync();
        openedPage.Url.Should().StartWith("http://localhost:30080", "because the service's node port is the reachable address");
        await openedPage.CloseAsync();
    }

    [Fact]
    public async Task Stopping_a_deployment_scales_it_to_zero_and_start_restores_its_replicas()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("k8s-web", AppsPage.RunningState);

        // When: the deployment card is stopped from its menu
        var menu = await apps.OpenCardMenuAsync("k8s-web");
        await AppsPage.MenuItem(menu, "Stop").ClickAsync();
        await apps.WaitForStateAsync("k8s-web", AppsPage.StoppedState);
        await apps.WaitForCardIdleAsync("k8s-web");

        var cancellationToken = TestContext.Current.CancellationToken;
        // Then: the deployment is scaled to zero
        (await GetFieldAsync("deployment", "k8s-web", "spec.replicas", cancellationToken))
            .Should().Be("0", "because stopping scales the deployment to zero");

        // When: its menu is opened again
        menu = await apps.OpenCardMenuAsync("k8s-web");
        // Then: it offers Start and not Stop
        (await AppsPage.MenuItem(menu, "Start").IsDisabledAsync()).Should().BeFalse();
        (await AppsPage.MenuItem(menu, "Stop").IsDisabledAsync()).Should().BeTrue();
        // When: Start is clicked
        await AppsPage.MenuItem(menu, "Start").ClickAsync();
        await apps.WaitForStateAsync("k8s-web", AppsPage.RunningState);

        // Then: the replica count from before the stop comes back
        (await GetFieldAsync("deployment", "k8s-web", "spec.replicas", cancellationToken))
            .Should().Be("2", "because start restores the replica count saved before the stop");
    }

    [Fact]
    public async Task Restarting_a_deployment_rolls_out_a_fresh_pod_template()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("k8s-web", AppsPage.RunningState);

        var cancellationToken = TestContext.Current.CancellationToken;
        var before = await GetRestartedAtAsync(cancellationToken);

        // When: the deployment card is restarted from its menu
        var menu = await apps.OpenCardMenuAsync("k8s-web");
        await AppsPage.MenuItem(menu, "Restart").ClickAsync();

        // Then: the deployment carries a new rollout timestamp
        // The app stays 'running' while the rollout replaces its pods, so verify against
        // the rollout annotation the way the docker tests verify container start times.
        var after = await WaitForAsync(
            () => GetRestartedAtAsync(cancellationToken),
            restartedAt => !string.IsNullOrEmpty(restartedAt) && restartedAt != before,
            $"until deployment k8s-web carries a new {RestartedAtAnnotation} annotation");

        after.Should().NotBe(before, "because restart stamps a fresh rollout timestamp");
        await apps.WaitForStateAsync("k8s-web", AppsPage.RunningState);
    }

    [Fact]
    public async Task Stopping_a_daemon_set_evicts_its_pods_and_start_clears_the_marker()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("k8s-agent", AppsPage.RunningState);

        // When: the daemon set card is stopped
        var menu = await apps.OpenCardMenuAsync("k8s-agent");
        await AppsPage.MenuItem(menu, "Stop").ClickAsync();
        await apps.WaitForStateAsync("k8s-agent", AppsPage.StoppedState);
        await apps.WaitForCardIdleAsync("k8s-agent");

        var cancellationToken = TestContext.Current.CancellationToken;
        // Then: its pods are parked behind the stop marker
        (await GetFieldAsync("daemonset", "k8s-agent", "spec.template.spec.nodeSelector", cancellationToken))
            .Should().Contain("dockerui.io/stopped", "because stopping parks the pods behind a node selector no node matches");

        // When: it is started from its menu
        menu = await apps.OpenCardMenuAsync("k8s-agent");
        await AppsPage.MenuItem(menu, "Start").ClickAsync();
        await apps.WaitForStateAsync("k8s-agent", AppsPage.RunningState);

        // Then: the marker is gone from its template
        (await GetFieldAsync("daemonset", "k8s-agent", "spec.template.spec.nodeSelector", cancellationToken))
            .Should().NotContain("dockerui.io/stopped", "because starting removes the stop marker");
    }

    [Fact]
    public async Task Stopping_a_stateful_set_scales_it_down_and_start_scales_it_back()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("k8s-store", AppsPage.RunningState);

        var cancellationToken = TestContext.Current.CancellationToken;

        // When: the stateful set card is stopped
        var menu = await apps.OpenCardMenuAsync("k8s-store");
        await AppsPage.MenuItem(menu, "Stop").ClickAsync();
        await apps.WaitForStateAsync("k8s-store", AppsPage.StoppedState);
        await apps.WaitForCardIdleAsync("k8s-store");

        // Then: it is scaled to zero
        (await GetFieldAsync("statefulset", "k8s-store", "spec.replicas", cancellationToken)).Should().Be("0");

        // When: it is started from its menu
        menu = await apps.OpenCardMenuAsync("k8s-store");
        await AppsPage.MenuItem(menu, "Start").ClickAsync();
        await apps.WaitForStateAsync("k8s-store", AppsPage.RunningState);

        // Then: its replicas come back
        (await GetFieldAsync("statefulset", "k8s-store", "spec.replicas", cancellationToken)).Should().Be("1");
    }

    [Fact]
    public async Task Restarting_a_standalone_pod_recreates_it_from_the_saved_spec()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("k8s-standalone", AppsPage.RunningState);

        var cancellationToken = TestContext.Current.CancellationToken;
        var beforeUid = await GetFieldAsync("pod", "k8s-standalone", "metadata.uid", cancellationToken);
        beforeUid.Should().NotBeEmpty("because the pod exists before the restart");

        // When: the standalone pod card is restarted
        var menu = await apps.OpenCardMenuAsync("k8s-standalone");
        await AppsPage.MenuItem(menu, "Restart").ClickAsync();

        // Then: the same pod name comes back with a new uid
        // Recreating is delete + wait-until-gone + create-from-snapshot: the same pod
        // name reappears with a new uid once the old one is fully terminated.
        await WaitForAsync(
            () => GetFieldAsync("pod", "k8s-standalone", "metadata.uid", cancellationToken),
            uid => !string.IsNullOrEmpty(uid) && uid != beforeUid,
            "until pod k8s-standalone is recreated");

        await apps.WaitForStateAsync("k8s-standalone", AppsPage.RunningState);

        // Then: the spec that made that possible is in the state file
        // The snapshot that made the recreation possible is in the state file the dashboard writes for
        // itself: what it observed about a card, not what its operator asked for.
        var observedState = await environment.ReadAppStateAsync(cancellationToken);
        observedState.Should().Contain("k8s-standalone").And.Contain("PodSpec", "because the dashboard keeps the pod spec snapshot that recreates it");
    }

    [Fact]
    public async Task Stopping_a_standalone_pod_deletes_it_and_its_card_disappears()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("k8s-standalone", AppsPage.RunningState);

        // When: the standalone pod card is stopped
        var menu = await apps.OpenCardMenuAsync("k8s-standalone");
        await AppsPage.MenuItem(menu, "Stop").ClickAsync();

        // Then: its card leaves the grid instead of staying there stopped
        // A deleted pod has no object left to list, so its card goes away entirely.
        await apps.Card("k8s-standalone").WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
        (await apps.Card("k8s-standalone").IsVisibleAsync())
            .Should().BeFalse("because a deleted pod has no object left to list, so the card leaves the grid rather than sitting there stopped");

        // Re-applying the demo workloads recreates the pod for the other tests, and the
        // dashboard picks it up again as a running card.
        await ApplyWorkloadsAsync(TestContext.Current.CancellationToken);
        await apps.WaitForStateAsync("k8s-standalone", AppsPage.RunningState);
    }

    [Fact]
    public async Task Logs_show_the_workload_pod_output()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("k8s-web", AppsPage.RunningState);

        // When: that card's View logs is used
        var menu = await apps.OpenCardMenuAsync("k8s-web");
        await AppsPage.MenuItem(menu, "View logs").ClickAsync();

        var dialog = await apps.OpenLogsDialogAsync("k8s-web logs");

        // Then: the dialog shows the newest pod's output as one section
        // A workload's logs come from its newest pod as a single section (the card menu
        // addressed the workload, not a pod). The log view (a terminal) only renders once
        // non-empty content has loaded, so waiting for its text proves the nginx pod wrote
        // its startup output.
        (await dialog.WaitForViewTextAsync()).Should().NotBeNullOrWhiteSpace("because the pod's startup output is shown");
    }

    const string RestartedAtAnnotation = "kubectl.kubernetes.io/restartedAt";

    static Task<string> GetRestartedAtAsync(CancellationToken cancellationToken)
        => GetFieldAsync("deployment", "k8s-web", $"spec.template.metadata.annotations.{EscapeDots(RestartedAtAnnotation)}", cancellationToken);

    /// <summary>Escapes the dots inside an annotation name so kubectl's jsonpath keeps it one key.</summary>
    static string EscapeDots(string key) => key.Replace(".", "\\.", StringComparison.Ordinal);

    /// <summary>Reads one field of a cluster object through kubectl; empty when the object or field is gone.</summary>
    static async Task<string> GetFieldAsync(string resource, string name, string fieldPath, CancellationToken cancellationToken, string? namespaceName = null)
    {
        List<string> arguments = ["--kubeconfig", "kubeconfig.yaml", "get", resource, name];

        if (namespaceName is not null)
            arguments.AddRange(["--namespace", namespaceName]);

        arguments.AddRange(["--ignore-not-found", "-o", $"jsonpath={{.{fieldPath}}}"]);

        var result = await DockerCli.RunToolAsync("kubectl", ScenarioDirectory, [.. arguments], cancellationToken);

        return result.Succeeded
            ? result.StandardOutput.Trim()
            : throw new InvalidOperationException(
                $"kubectl get {resource} {name} failed with exit code {result.ExitCode}." +
                $"\n--- stdout ---\n{result.StandardOutput}" +
                $"\n--- stderr ---\n{result.StandardError}");
    }

    /// <summary>
    /// Sends one of the card actions straight to the API, addressed by card key: the point of
    /// these assertions is which workload the key reaches, and the UI's menu needs the same
    /// identity anyway.
    /// </summary>
    async Task<HttpResponseMessage> PostAppActionAsync(string path, CancellationToken cancellationToken)
    {
        using var client = new HttpClient();
        return await client.PostAsync(new Uri(environment.BaseUrl, path), content: null, cancellationToken);
    }

    static Task<DockerResult> ApplyWorkloadsAsync(CancellationToken cancellationToken)
        => DockerCli.EnsureSucceededToolAsync(
            "kubectl",
            ScenarioDirectory,
            ["--kubeconfig", "kubeconfig.yaml", "apply", "-f", "workloads.yaml"],
            cancellationToken);

    /// <summary>Polls the reader until the value satisfies the predicate; throws on timeout.</summary>
    static async Task<string> WaitForAsync(Func<Task<string>> reader, Func<string, bool> isExpected, string because, int timeoutMs = AppsPage.StateChangeTimeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        string last = string.Empty;

        while (DateTime.UtcNow < deadline)
        {
            last = await reader();

            if (isExpected(last))
                return last;

            await Task.Delay(2_000);
        }

        throw new TimeoutException($"Timed out waiting {because}; last observed value: '{last}'.");
    }
}
