using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// End-to-end tests for splitting compose stack services into their own cards and joining
/// them back: a part card acts on its own containers, the stack card keeps the remaining
/// services, the menus offer the actions where they make sense, and the split is persisted
/// in the scenario's appsettings.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class SplitJoinScenarioTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
{
    /// <summary>
    /// Starts and ends each test from the settings the environment was brought up with. That
    /// environment is a collection fixture - one dashboard and its demo stacks for the whole run -
    /// and its settings file is a fixture tracked in git, so a test that changed one and never put it
    /// back would change it for every test that follows. See <see cref="ScenarioStateGuard"/>.
    /// </summary>
    public ValueTask InitializeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    /// <summary>How long to wait for a split (or join) to be persisted into the scenario's appsettings.</summary>
    const int SettingsWriteTimeoutSeconds = 15;

    static readonly string WebStackDirectory = Paths.CombineE2e("scenarios/basic/stacks/web-stack");

    static readonly string[] OnlyNginx = ["nginx"];
    static readonly string[] OnlyRedis = ["redis"];
    static readonly string[] NginxAndRedis = ["nginx", "redis"];

    [Fact]
    public async Task Splitting_a_service_shows_it_as_its_own_card()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        try
        {
            await StartUnsplitAsync(apps, cancellationToken);
            await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

            // When: one service of the stack is split out
            await apps.SplitServiceAsync("web-stack", "nginx");
            await apps.WaitForStateAsync("nginx", AppsPage.RunningState);
            await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

            // Then: the part is its own card, named for the service and pointed at its port
            // The part card shows the service name, is linked to the service's published
            // port, and remembers the stack it was split from...
            using var client = new ScenarioApiClient(environment);
            var appList = await client.GetAppsAsync(cancellationToken);

            var nginx = FindApp(appList, "Docker:web-stack:nginx");
            nginx.GetProperty("displayName").GetString().Should().Be("nginx", "because the part card shows the service name");
            nginx.GetProperty("splitFrom").GetString().Should().Be("Docker:web-stack", "because the part remembers the stack it was split from");
            nginx.GetProperty("url").GetString().Should().Be("http://localhost:8081", "because the part links to the service's published port");

            // Then: the stack card keeps only the services that were not split
            // ...and the stack card keeps only the remaining services (redis publishes no port).
            var stack = FindApp(appList, "Docker:web-stack");
            stack.GetProperty("url").GetString().Should().BeNull("because the remaining service (redis) publishes no port");
            ServiceNames(stack).Should().BeEquivalentTo(OnlyRedis);
            SplitServices(stack).Should().BeEquivalentTo(OnlyNginx);

            // Then: and the split is written to the settings file
            // The split is persisted in the scenario's appsettings (bind-mounted into the dashboard).
            await WaitForSplitStoredAsync(OnlyNginx, cancellationToken);
        }
        finally
        {
            await EnsureUnsplitAsync(cancellationToken);
        }
    }

    [Fact]
    public async Task Stopping_a_part_stops_only_its_containers()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        try
        {
            await StartUnsplitAsync(apps, cancellationToken);
            await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);
            await apps.SplitServiceAsync("web-stack", "nginx");
            await apps.WaitForStateAsync("nginx", AppsPage.RunningState);

            // When: the part card is stopped from its own menu
            // Stopping the part stops only its own containers...
            var menu = await apps.OpenCardMenuAsync("nginx");
            await AppsPage.MenuItem(menu, "Stop").ClickAsync();
            await apps.WaitForStateAsync("nginx", AppsPage.StoppedState);

            // Then: the stack and its remaining service keep running
            // ...while the stack keeps running with its remaining service.
            await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

            (await IsContainerRunningAsync("web-stack-nginx-1", cancellationToken))
                .Should().BeFalse("because stopping the part stops the service's container");
            (await IsContainerRunningAsync("web-stack-redis-1", cancellationToken))
                .Should().BeTrue("because the stack's remaining service keeps running");
        }
        finally
        {
            await EnsureUnsplitAsync(cancellationToken);
        }
    }

    [Fact]
    public async Task Joining_a_part_merges_it_back_into_the_stack()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        try
        {
            await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);
            await apps.SplitServiceAsync("web-stack", "nginx");
            await apps.WaitForStateAsync("nginx", AppsPage.RunningState);

            // Stop the part, so the join's effect on the card list is visible either way.
            var menu = await apps.OpenCardMenuAsync("nginx");
            await AppsPage.MenuItem(menu, "Stop").ClickAsync();
            await apps.WaitForStateAsync("nginx", AppsPage.StoppedState);

            // When: that part is joined back
            // Joining removes the part card and brings the stack card back.
            await apps.JoinPartAsync("nginx");
            await apps.WaitForAppAsync("web-stack");

            // Then: no container was started or stopped by the join
            // Joining is pure reorganization: it does not start or stop containers.
            (await IsContainerRunningAsync("web-stack-nginx-1", cancellationToken))
                .Should().BeFalse("because joining does not start the service's container");
            (await IsContainerRunningAsync("web-stack-redis-1", cancellationToken))
                .Should().BeTrue("because joining does not stop the remaining service's container");

            // Then: the stack card lists both services again, with no split left
            // The stack is whole again in the API: both services on the card, no split left.
            using var client = new ScenarioApiClient(environment);
            var appList = await client.GetAppsAsync(cancellationToken);
            var stack = FindApp(appList, "Docker:web-stack");
            ServiceNames(stack).Should().BeEquivalentTo(NginxAndRedis);
            SplitServices(stack).Should().BeEmpty("because every service is back on the stack");
            stack.GetProperty("splitFrom").GetString().Should().BeNull("because a whole stack has no part to join");

            // Then: and the split entry is gone from the settings file
            await WaitForSplitRemovedAsync(cancellationToken);
        }
        finally
        {
            await EnsureUnsplitAsync(cancellationToken);
        }
    }

    [Fact]
    public async Task Splitting_every_service_hides_the_stack_card()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        try
        {
            await StartUnsplitAsync(apps, cancellationToken);
            await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);
            // When: every service of the stack is split out
            await apps.SplitServiceAsync("web-stack", "nginx");
            await apps.WaitForStateAsync("nginx", AppsPage.RunningState);
            await apps.SplitServiceAsync("web-stack", "redis");
            await apps.WaitForStateAsync("redis", AppsPage.RunningState);

            // Then: the stack card has nothing left to show and is gone
            // With every service split out, the stack card has nothing left to show.
            await apps.Card("web-stack").WaitForAsync(
                new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

            // When: one part is joined back
            // Joining one part brings the stack card back with just the joined service.
            await apps.JoinPartAsync("nginx");
            await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

            // Then: the stack holds the joined service and the other part stays its own card
            using var client = new ScenarioApiClient(environment);
            var appList = await client.GetAppsAsync(cancellationToken);
            var stack = FindApp(appList, "Docker:web-stack");
            ServiceNames(stack).Should().BeEquivalentTo(OnlyNginx, "because the joined service is back on the stack card");
            SplitServices(stack).Should().BeEquivalentTo(OnlyRedis, "because the other service is still split out");

            var redis = FindApp(appList, "Docker:web-stack:redis");
            redis.GetProperty("splitFrom").GetString().Should().Be("Docker:web-stack", "because the other part is still its own card");

            // Then: the settings file keeps only the other service as split
            await WaitForSplitStoredAsync(OnlyRedis, cancellationToken);
        }
        finally
        {
            await EnsureUnsplitAsync(cancellationToken);
        }
    }

    [Fact]
    public async Task The_card_menus_offer_split_and_join_where_it_makes_sense()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        try
        {
            await StartUnsplitAsync(apps, cancellationToken);
            await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);
            await apps.SplitServiceAsync("web-stack", "nginx");
            await apps.WaitForStateAsync("nginx", AppsPage.RunningState);

            // Then: the part's menu offers Join and no Split
            // The part's menu offers Join (and no Split: a part has nothing left to split).
            var partMenu = await apps.OpenCardMenuAsync("nginx");
            (await AppsPage.MenuItem(partMenu, AppsPage.JoinLabel).CountAsync())
                .Should().Be(1, "because a part can be joined back into its stack");
            (await AppsPage.MenuItem(partMenu, AppsPage.SplitLabel).CountAsync())
                .Should().Be(0, "because a part has nothing left to split");

            // Then: the stack's Split submenu lists the remaining service plain and the split one checked
            // The stack's Split submenu lists the remaining services (actionable, no icon)
            // and the already split ones (checked, informational). The menu renders the app list the
            // page holds, so each entry is waited for before it is counted - and the split the checked
            // entry stands for is first confirmed in the settings file, which is what the menu reads.
            await WaitForSplitStoredAsync(OnlyNginx, cancellationToken);
            var stackMenu = await apps.OpenCardMenuAsync("web-stack");
            var splitSubmenu = await apps.OpenGroupSubmenuAsync(stackMenu, AppsPage.SplitLabel);

            var redisItem = AppsPage.MenuItem(splitSubmenu, "redis");
            (await redisItem.CountAsync()).Should().Be(1, "because the remaining service can be split");
            await AppsPage.WaitForSplitMarkAsync(splitSubmenu, "redis", marked: false);
            (await redisItem.Locator("svg").CountAsync()).Should().Be(0, "because an actionable entry has no icon");

            var nginxItem = AppsPage.MenuItem(splitSubmenu, "nginx");
            (await nginxItem.CountAsync()).Should().Be(1, "because the split service is listed");
            await AppsPage.WaitForSplitMarkAsync(splitSubmenu, "nginx", marked: true);
            (await nginxItem.Locator("svg").CountAsync()).Should().Be(1, "because the split service is marked with a check");

            // Then: and a single-service stack offers no Split at all
            // A single-service stack offers no Split at all: splitting the only service
            // would leave nothing.
            var soloMenu = await apps.OpenCardMenuAsync("solo-stack");
            (await AppsPage.MenuItem(soloMenu, AppsPage.SplitLabel).CountAsync())
                .Should().Be(0, "because a single-service stack has nothing to split");
        }
        finally
        {
            await EnsureUnsplitAsync(cancellationToken);
        }
    }

    /// <summary>
    /// A menu that shows no icon in front of its rows shows no column there either. The Split submenu
    /// is the case a person sees: its rows are service names, and an empty icon-wide gap in front of
    /// every one of them reads as a layout mistake. The column is a property of a list, not of a row,
    /// which is why the test measures it in both of its states: with nothing drawn in it the labels
    /// start at the menu's own padding, and once one service is split out - a row that draws a check
    /// there - the column returns for every row of that submenu, exactly as wide as the column the
    /// card menu itself uses, so the labels still line up.
    /// </summary>
    [Fact]
    public async Task A_submenu_of_names_reserves_no_column_for_an_icon_it_does_not_show()
    {
        // The width app-menu.tsx gives an icon, and so the least a reserved column can add.
        const double IconColumnWidthPx = 16;
        // Two rows of one menu are laid out by the same box, so any real difference is a bug;
        // sub-pixel rounding is not.
        const double AlignmentTolerancePx = 1;

        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        try
        {
            await StartUnsplitAsync(apps, cancellationToken);
            await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

            // When: a card menu whose every row draws an icon is opened
            // The card menu is the control: every one of its rows draws an icon, so all of its labels
            // start after that column.
            var menu = await apps.OpenCardMenuAsync("web-stack");
            var stopInset = await AppsPage.LabelInsetAsync(menu, "Stop");
            // Then: its rows start their labels at one offset
            (await AppsPage.LabelInsetAsync(menu, AppsPage.SplitLabel))
                .Should().BeApproximately(stopInset, AlignmentTolerancePx,
                    "because the rows of one menu line their labels up");

            // When: its Split submenu is opened with nothing split out
            // Nothing split out: the submenu draws no icon and no check, so it draws no column.
            var splitSubmenu = await apps.OpenGroupSubmenuAsync(menu, AppsPage.SplitLabel);
            await AppsPage.WaitForSplitMarkAsync(splitSubmenu, "nginx", marked: false);
            await AppsPage.WaitForSplitMarkAsync(splitSubmenu, "redis", marked: false);

            // Then: no column is reserved there and its labels start at the menu's own padding
            var nginxInset = await AppsPage.LabelInsetAsync(splitSubmenu, "nginx");
            (await AppsPage.LabelInsetAsync(splitSubmenu, "redis"))
                .Should().BeApproximately(nginxInset, AlignmentTolerancePx,
                    "because the rows of the submenu line their labels up with each other");
            (stopInset - nginxInset)
                .Should().BeGreaterThanOrEqualTo(IconColumnWidthPx,
                    "because a list that draws nothing in front of its rows draws no column there");

            // When: a service is split out from that submenu, so one row draws a check
            // One service split out through that same open submenu — it is already waiting with both
            // entries unmarked, which is the precondition SplitServiceAsync would have re-established.
            // A check now marks that row, so the column comes back: for every row of that list, at the
            // same offset the card menu's own rows use.
            await AppsPage.MenuItem(splitSubmenu, "nginx").ClickAsync();
            await apps.WaitForStateAsync("nginx", AppsPage.RunningState);
            await WaitForSplitStoredAsync(OnlyNginx, cancellationToken);

            var markedMenu = await apps.OpenCardMenuAsync("web-stack");
            var markedSubmenu = await apps.OpenGroupSubmenuAsync(markedMenu, AppsPage.SplitLabel);
            await AppsPage.WaitForSplitMarkAsync(markedSubmenu, "nginx", marked: true);

            // Then: the column is reserved for every row, at the offset the card menu already uses
            var markedInset = await AppsPage.LabelInsetAsync(markedSubmenu, "nginx");
            (await AppsPage.LabelInsetAsync(markedSubmenu, "redis"))
                .Should().BeApproximately(markedInset, AlignmentTolerancePx,
                    "because a column drawn by one row is reserved by every row of that list");
            markedInset
                .Should().BeApproximately(stopInset, AlignmentTolerancePx,
                    "because it is the same column the rows with icons already use, not a second one");
        }
        finally
        {
            await EnsureUnsplitAsync(cancellationToken);
        }
    }

    /// <summary>
    /// A split entry that names a service with no card is dropped out of the settings file rather than left
    /// there unread. Such an entry never drew a card and nothing acted on it, so the file was the only place
    /// the stale name still had any effect - and the file is the one place a person reads and diffs. Two
    /// things are deliberately left alone, and the test says so: a live service in the same entry keeps its
    /// entry and its card (pruning an entry is not joining a part), and the entry of a stack that is not
    /// deployed stays, because that is intent for when it comes back - the same answer a colour or a hidden
    /// state gives the same stack.
    /// </summary>
    [Fact]
    public async Task A_split_entry_that_names_no_card_is_dropped_from_the_settings()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        const string StaleService = "removed-service";
        const string AbsentStackKey = "Docker:removed-stack";
        var original = await environment.ReadSettingsAsync(cancellationToken);

        try
        {
            // When: the settings file is written with one stale service and one entry for an absent stack
            // Written by hand, because nothing in the interface leaves this behind: one service the compose
            // file still has and one it no longer has - what editing a compose file leaves in the file -
            // next to the entry of a stack that is simply not deployed.
            var settings = JsonNode.Parse(original)!.AsObject();
            settings["DockerUI"]!["AppSplits"] = new JsonArray
            {
                new JsonObject
                {
                    ["Key"] = "Docker:web-stack",
                    ["Services"] = new JsonArray(
                        [.. new[] { OnlyNginx[0], StaleService }.Select(service => (JsonNode)service)]),
                },
                new JsonObject
                {
                    ["Key"] = AbsentStackKey,
                    ["Services"] = new JsonArray([(JsonNode)"db"]),
                },
            };
            var wroteFixtureAt = DateTimeOffset.UtcNow;
            await environment.WriteSettingsAsync(settings.ToJsonString() + Environment.NewLine, cancellationToken);

            // Then: the file is rewritten to name only the service that has a card
            // The next builds of the app list are what know what exists, and the monitor polls one every
            // PollIntervalSeconds (2s in this scenario). A service missing from a single build is only
            // remembered, not removed, so this asks for the file to read exactly the live service: it
            // starts as [nginx, removed-service], so an unpruned file never passes it.
            await WaitForSplitStoredAsync(OnlyNginx, cancellationToken, wroteFixtureAt);

            // Then: the entry of a stack that is not deployed is left alone
            using (var document = await environment.ReadSettingsDocumentAsync(cancellationToken))
            {
                ScenarioSettingsJson.Records(document.RootElement, "AppSplits")
                    .Select(entry => entry.GetProperty(ScenarioSettingsJson.KeyMember).GetString())
                    .Should().Contain(AbsentStackKey,
                        "because a stack that is not deployed keeps the split it was given, like it keeps its color");
            }

            // Then: the live half of that entry still describes its card, and the stale name has none
            using var client = new ScenarioApiClient(environment);
            var appList = await client.GetAppsAsync(cancellationToken);

            FindApp(appList, "Docker:web-stack:nginx")
                .GetProperty("displayName").GetString().Should().Be("nginx",
                    "because the live half of that entry still describes a card of its own");
            SplitServices(FindApp(appList, "Docker:web-stack")).Should().BeEquivalentTo(OnlyNginx,
                "because the stack card still says which of its services is split out");
            appList.EnumerateArray().Select(app => app.GetProperty("key").GetString())
                .Should().NotContain($"Docker:web-stack:{StaleService}",
                    "because a service the compose file does not have has no card to keep");
        }
        finally
        {
            // The settings back as the fixture has them (no split section), and the stack back as the
            // scenario started it: the entry above split nginx, so that part card is real.
            await environment.WriteSettingsAsync(original, cancellationToken);
            await EnsureUnsplitAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Puts the web stack back the way the scenario started it: joins any parts a previous
    /// test (or a crashed run) left behind and brings the whole stack back up.
    /// </summary>
    async Task EnsureUnsplitAsync(CancellationToken cancellationToken)
    {
        using var client = new ScenarioApiClient(environment);

        // Joining a key that is not a split part fails with a 409, which is fine here.
        foreach (var service in NginxAndRedis)
        {
            try
            {
                using var response = await client.JoinAppAsync($"Docker:web-stack:{service}", cancellationToken);
            }
            catch (HttpRequestException)
            {
                // Not a split part (or the dashboard is unreachable); the compose up below restores the stack.
            }
        }

        await DockerCli.EnsureSucceededAsync(WebStackDirectory, ["compose", "up", "-d"], cancellationToken);
    }

    /// <summary>
    /// One card of the app list, found by its key: the test asserts the key grammar as
    /// part of asserting the split, and a name would not identify a part unambiguously.
    /// </summary>
    static JsonElement FindApp(JsonElement apps, string key)
    {
        var app = apps
            .EnumerateArray()
            .FirstOrDefault(element => string.Equals(element.GetProperty("key").GetString(), key, StringComparison.Ordinal));

        return app.ValueKind == JsonValueKind.Undefined
            ? throw new TimeoutException($"The app '{key}' was not found in the app list.")
            : app;
    }

    static string[] ServiceNames(JsonElement app) =>
        [.. app.GetProperty("services").EnumerateArray().Select(service => service.GetProperty("name").GetString()!)];

    static string[] SplitServices(JsonElement app) =>
        [.. app.GetProperty("splitServices").EnumerateArray().Select(service => service.GetString()!)];

    /// <summary>Whether the daemon reports the container as running.</summary>
    static async Task<bool> IsContainerRunningAsync(string containerName, CancellationToken cancellationToken)
    {
        var result = await DockerCli.RunAsync(
            Paths.RepoRoot,
            ["inspect", "--format", "{{.State.Running}}", containerName],
            cancellationToken);

        return result.Succeeded &&
               string.Equals(result.StandardOutput.Trim(), "true", StringComparison.Ordinal);
    }

    /// <summary>
    /// Waits until the scenario's appsettings (bind-mounted into the dashboard) carry the expected split of
    /// the web stack. A timeout quotes the dashboard's own log for the window since the caller asked, because
    /// only an entry of a <em>present</em> stack that reports no such service is ever removed by the dashboard
    /// — and the log says which ones it removed.
    /// </summary>
    async Task WaitForSplitStoredAsync(
        string[] services,
        CancellationToken cancellationToken,
        DateTimeOffset? sinceUtc = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(SettingsWriteTimeoutSeconds);

        while (true)
        {
            string[] stored = [];

            try
            {
                using var document = JsonDocument.Parse(await environment.ReadSettingsAsync(cancellationToken));
                stored =
                [
                    .. ScenarioSettingsJson.FindEntry(
                        document.RootElement.GetProperty("DockerUI").GetProperty("AppSplits"),
                        "Key",
                        "Docker:web-stack")?
                        .GetProperty("Services")
                        .EnumerateArray()
                        .Select(service => service.GetString()!) ?? [],
                ];
            }
            catch (KeyNotFoundException)
            {
                // The split has not been persisted yet.
            }
            catch (JsonException)
            {
                // The settings file is mid-rewrite; read it again.
            }

            if (stored.SequenceEqual(services, StringComparer.Ordinal))
                return;

            if (DateTime.UtcNow >= deadline)
            {
                // A test that names no instant still gets the window it just waited through.
                var since = sinceUtc ?? DateTimeOffset.UtcNow.AddSeconds(-SettingsWriteTimeoutSeconds);
                var logs = await environment.GetDashboardLogsSinceAsync(since, cancellationToken);
                var splitLines = (logs.StandardOutput + logs.StandardError)
                    .Split('\n')
                    .Where(line => line.Contains("split", StringComparison.OrdinalIgnoreCase))
                    .Aggregate(string.Empty, (current, line) => current + "\n" + line.TrimEnd());

                throw new TimeoutException(
                    $"The scenario's appsettings do not carry the expected split [{string.Join(", ", services)}]; "
                    + $"found [{string.Join(", ", stored)}]. Dashboard log lines about splits:{splitLines}");
            }

            await Task.Delay(200, cancellationToken);
        }
    }

    /// <summary>
    /// The baseline the split tests describe: this stack has nothing split, in its settings file and on the
    /// page. Their own cleanups join the parts back, and a join reaches the grid a moment later - a page
    /// loaded in that moment still shows the part card, and the stack's Split submenu already marks that
    /// service, which is an entry a click does nothing to. Reading the file is not enough on its own: the
    /// menu renders the app list the page holds, so the grid is asked as well.
    /// </summary>
    async Task StartUnsplitAsync(AppsPage apps, CancellationToken cancellationToken)
    {
        await WaitForSplitRemovedAsync(cancellationToken);

        foreach (var service in NginxAndRedis)
            await apps.WaitForCardGoneAsync(service);
    }

    /// <summary>Waits until the scenario's appsettings carry no split of the web stack anymore.</summary>
    async Task WaitForSplitRemovedAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(SettingsWriteTimeoutSeconds);

        while (true)
        {
            var splitStored = false;

            try
            {
                using var document = JsonDocument.Parse(await environment.ReadSettingsAsync(cancellationToken));
                splitStored = document.RootElement
                    .TryGetProperty("DockerUI", out var dockerUi) &&
                    dockerUi.TryGetProperty("AppSplits", out var splits) &&
                    ScenarioSettingsJson.HasEntry(splits, "Key", "Docker:web-stack");
            }
            catch (JsonException)
            {
                // The settings file is mid-rewrite; read it again.
            }

            if (!splitStored)
                return;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("The split was not removed from the scenario's appsettings.");

            await Task.Delay(200, cancellationToken);
        }
    }
}
