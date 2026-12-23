using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using static E2E.Tests.Basic.ScenarioTestHelpers;

namespace E2E.Tests.Basic;

/// <summary>
/// The dashboard as one of its own cards: its stack is hidden by default, its menu holds its own actions,
/// it can be renamed, it can restart its own container, and it reloads the settings file it is given -
/// including one that was cut off mid-write. These are the verbs that act on the dashboard rather than on
/// a stack it is watching.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class DashboardManagementTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
{
    /// <summary>
    /// Starts each test from the settings the environment was brought up with. That environment is a
    /// collection fixture - one dashboard and nine demo stacks for the whole run - and the settings file
    /// is a fixture tracked in git, so a test that changed one and never put it back would change it for
    /// every test that follows. See <see cref="ScenarioStateGuard"/>.
    /// </summary>
    public ValueTask InitializeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    /// <summary>How long to wait for the dashboard's own container to stop or come back.</summary>
    const int SelfActionTimeoutSeconds = 120;

    [Fact]
    public async Task Dashboard_stack_is_hidden_by_default()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // The scenario runs the dashboard from the 'basic' compose project, which has no
        // per-app settings; it must be hidden without any configuration.
        (await apps.Card("basic").CountAsync()).Should().Be(0, "because the dashboard's own stack is hidden by default");
    }

    [Fact]
    public async Task Dashboard_menu_offers_the_dashboard_actions()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var menu = await apps.OpenDashboardMenuAsync();

        string[] expectedItems =
            ["Add shortcut", "LAN Scanner", "View logs", "Rename", "Theme", "Restart"];

        foreach (var label in expectedItems)
        {
            (await AppsPage.MenuItem(menu, label).CountAsync())
                .Should().Be(1, $"because the dashboard menu offers '{label}'");
        }

        // The theme options are grouped under the 'Theme' item's submenu.
        var themeMenu = await apps.OpenGroupSubmenuAsync(menu, "Theme");
        string[] themeOptions = ["System", "Light", "Dark", "Dark blue", "Docker"];

        foreach (var label in themeOptions)
        {
            (await AppsPage.MenuItem(themeMenu, label).CountAsync())
                .Should().Be(1, $"because the theme submenu offers '{label}'");
        }
    }

    [Fact]
    public async Task The_LAN_Scanner_starts_empty_and_a_scan_writes_no_subnet_down()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // This scenario sets no 'DockerUI:Lan:Subnet', so the dialog opens with an empty field: a scan is
        // asked for, not configured, and nobody's idea of a home network is quietly assumed.
        await apps.OpenLanScannerAsync();
        (await apps.LanScanDialog.GetByLabel("Subnet").InputValueAsync())
            .Should().BeEmpty("because nothing is saved to prefill, and no hidden default belongs in a field a person reads");

        // The empty field is the api's default subnet - one default, stated in both places it is read. The
        // scan is stopped where it stands: what is checked here is what a scan changes, which is nothing.
        await apps.StartScanInDialogAsync(string.Empty);
        await apps.LanScanStatus.GetByText("Looking for hosts")
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        using var client = new ScenarioApiClient(environment);
        var snapshot = await client.GetLanScanAsync(TestContext.Current.CancellationToken);
        snapshot.GetProperty("options").GetProperty("subnet").GetString()
            .Should().Be("192.168.1.0/24", "because an empty field means the default subnet the dialog names");

        await apps.CancelScanInDialogAsync();
        await apps.LanScanStatus.GetByText("Scan stopped")
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        (await environment.ReadSettingsAsync(TestContext.Current.CancellationToken))
            .Should().NotContain("Subnet", "because the network a scan looked at belongs to the run, not to the settings");
    }

    [Fact]
    public async Task Dashboard_menu_renames_the_dashboard()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var cancellationToken = TestContext.Current.CancellationToken;
        var dialog = apps.RenameDialog;

        var menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "Rename").ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
            .FillAsync("E2E Dashboard");
        await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Save", Exact = true })
            .ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        // The page title switches to the new name, and the settings API confirms it.
        await apps.WaitForTitleAsync("E2E Dashboard", cancellationToken);
        (await GetDashboardNameAsync(cancellationToken))
            .Should().Be("E2E Dashboard", "because the rename is stored in the settings");

        // Restoring the default name clears the setting from the scenario's appsettings.
        menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "Rename").ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
            .FillAsync("Docker UI");
        await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Save", Exact = true })
            .ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        await apps.WaitForTitleAsync("Docker UI", cancellationToken);

        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (true)
        {
            using var document = JsonDocument.Parse(
                await environment.ReadSettingsAsync(cancellationToken));

            if (!document.RootElement.GetProperty("DockerUI").TryGetProperty("Name", out _))
                break;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("The default dashboard name was not removed from appsettings.");

            await Task.Delay(200, cancellationToken);
        }
    }

    [Fact]
    public async Task Settings_reload_survives_a_truncated_settings_file()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var original = await environment.ReadSettingsAsync(cancellationToken);

        const string ReloadedName = "E2E Reloaded";

        try
        {
            // A truncated file is what a reload racing an in-place save hits: the document
            // is unparsable (InvalidDataException), not only locked. The monitor must
            // swallow that, keep the last good settings, and leave the new write time
            // unrecorded so the next cycle retries the reload.
            await environment.WriteSettingsAsync(original[..(original.Length / 2)], cancellationToken);

            // More than one monitor cycle (the default PollIntervalSeconds is 5), so the
            // failed reload above has certainly been attempted before the retry is written.
            await Task.Delay(TimeSpan.FromSeconds(12), cancellationToken);

            (await GetDashboardNameAsync(cancellationToken))
                .Should().Be("Docker UI", "because a failed reload leaves the last good settings in place");

            var settings = JsonNode.Parse(original)!.AsObject();
            settings["DockerUI"]!["Name"] = ReloadedName;
            await environment.WriteSettingsAsync(settings.ToJsonString() + Environment.NewLine, cancellationToken);

            await WaitForDashboardNameAsync(ReloadedName, "The settings written after the truncated file were never applied", cancellationToken);
        }
        finally
        {
            // Restore the scenario's settings and wait for that reload too, so no later
            // test runs against a renamed dashboard.
            await environment.WriteSettingsAsync(original, cancellationToken);
            await WaitForDashboardNameAsync("Docker UI", "The restored appsettings were never reloaded", cancellationToken);
        }
    }

    [Fact]
    public async Task Dashboard_menu_restarts_its_own_container()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var cancellationToken = TestContext.Current.CancellationToken;
        var startedAtBefore = await ContainerStartedAtAsync("docker-ui-e2e-basic", cancellationToken);

        var menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "Restart").ClickAsync();

        // The overlay takes over while the container comes back; the page reloads itself
        // once the API responds.
        await apps.Page.GetByText("Restarting dashboard…").WaitForAsync(
            new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // The restart re-creates the container, which changes its start time; the API is
        // still up while the restart is pending, so wait for the restart itself.
        var startedAtAfter = await WaitUntilContainerStartedAtChangesAsync(
            "docker-ui-e2e-basic",
            startedAtBefore,
            cancellationToken);
        await WaitForDashboardApiAsync(environment.BaseUrl, cancellationToken);
        await apps.WaitForAppAsync("web-stack", AppsPage.StateChangeTimeoutMs);

        startedAtAfter
            .Should().NotBe(startedAtBefore, "because the restart action restarts the dashboard's own container");
    }

    async Task<string> GetDashboardNameAsync(CancellationToken cancellationToken)
    {
        using var client = new ScenarioApiClient(environment);
        var settings = await client.GetSettingsAsync(cancellationToken);

        return settings.GetProperty("name").GetString() ?? string.Empty;
    }

    /// <summary>
    /// Waits for the settings api to report <paramref name="name"/>: a settings-file edit
    /// only takes effect once the app-state monitor reloads it, one poll cycle later.
    /// </summary>
    async Task WaitForDashboardNameAsync(string name, string waitedFor, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (true)
        {
            var current = await GetDashboardNameAsync(cancellationToken);
            if (current == name)
                return;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"{waitedFor}; the name is still '{current}'.");

            await Task.Delay(500, cancellationToken);
        }
    }

    static async Task WaitForDashboardApiAsync(Uri baseUrl, CancellationToken cancellationToken)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var settingsUrl = new Uri(baseUrl, "api/settings");
        var deadline = DateTime.UtcNow.AddSeconds(SelfActionTimeoutSeconds);

        while (true)
        {
            try
            {
                using var response = await client.GetAsync(settingsUrl, cancellationToken);
                if (response.IsSuccessStatusCode)
                    return;
            }
            catch (HttpRequestException)
            {
                // The dashboard is still down; keep waiting.
            }
            catch (TaskCanceledException)
            {
                // The request timed out; the dashboard is probably still starting up.
            }

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"The dashboard at {baseUrl} did not come back within {SelfActionTimeoutSeconds}s.");

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }
    }

    static async Task<string> WaitUntilContainerStartedAtChangesAsync(
        string containerName,
        string previousStartedAt,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(SelfActionTimeoutSeconds);

        while (true)
        {
            var startedAt = await ContainerStartedAtAsync(containerName, cancellationToken);

            if (startedAt != previousStartedAt)
                return startedAt;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"Container {containerName} was not restarted within {SelfActionTimeoutSeconds}s.");

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }
    }
}
