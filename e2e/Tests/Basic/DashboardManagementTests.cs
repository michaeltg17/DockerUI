using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using static E2E.Tests.Basic.ScenarioTestHelpers;

namespace E2E.Tests.Basic;

/// <summary>
/// The dashboard as one of its own cards: its stack is in neither app list, its own verbs still reach its own
/// container, its menu holds its own actions, and it reloads the settings file it is given - including one that
/// was cut off mid-write. These are the things that concern the dashboard rather than a stack it is watching.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class DashboardManagementTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
{
    /// <summary>
    /// Starts each test from the settings the environment was brought up with. That environment is a
    /// collection fixture - one dashboard and its demo stacks for the whole run - and the settings file
    /// is a fixture tracked in git, so a test that changed one and never put it back would change it for
    /// every test that follows. See <see cref="ScenarioStateGuard"/>.
    /// </summary>
    public ValueTask InitializeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    /// <summary>How long to wait for the dashboard's own container to stop or come back.</summary>
    const int DashboardRestartTimeoutSeconds = 120;

    [Fact]
    public async Task Dashboard_stack_is_hidden_by_default()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // Then: the dashboard's own stack is not on the grid
        // The scenario runs the dashboard from the 'basic' compose project, which has no
        // per-app settings; it must be hidden without any configuration.
        (await apps.Card("basic").CountAsync()).Should().Be(0, "because the dashboard's own stack is hidden by default");

        // Then: and it is not offered as a hidden card either
        // And it is not offered as a hidden card either: an ordinary hidden card can be shown again, this one
        // cannot, so it is in neither list - which is why the api has two verbs that name no card at all.
        using var client = new ScenarioApiClient(environment);
        var hidden = await client.GetHiddenAppsAsync(TestContext.Current.CancellationToken);
        hidden.EnumerateArray().Select(app => app.GetProperty("key").GetString())
            .Should().NotContain("Docker:basic",
                "because the dashboard's own card is hidden with no way to show it");
    }

    [Fact]
    public async Task Dashboard_menu_offers_the_dashboard_actions()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // When: the dashboard menu is opened
        var menu = await apps.OpenDashboardMenuAsync();

        // Then: it offers the dashboard's own actions
        string[] expectedItems =
            ["Add shortcut", "LAN Scanner", "View logs", "View hidden apps", "Theme", "Authentication"];

        foreach (var label in expectedItems)
        {
            (await AppsPage.MenuItem(menu, label).CountAsync())
                .Should().Be(1, $"because the dashboard menu offers '{label}'");
        }

        // Then: and none of the items this build removed
        // The two items this build removed. Named because a menu is the only place a person looks for an
        // action, and an item that leads to nothing is worse than no item at all.
        foreach (var label in new[] { "Rename", "Restart" })
        {
            (await AppsPage.MenuItem(menu, label).CountAsync())
                .Should().Be(0, $"because the dashboard menu no longer offers '{label}'");
        }

        // When: the theme submenu is opened
        // The theme options are grouped under the 'Theme' item's submenu.
        var themeMenu = await apps.OpenGroupSubmenuAsync(menu, "Theme");
        string[] themeOptions = ["System", "Light", "Dark", "Dark blue", "Docker"];

        // Then: it offers every theme option
        foreach (var label in themeOptions)
        {
            (await AppsPage.MenuItem(themeMenu, label).CountAsync())
                .Should().Be(1, $"because the theme submenu offers '{label}'");
        }
    }

    [Fact]
    public async Task The_LAN_Scanner_starts_empty_and_a_scan_writes_no_subnet_down()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // When: the LAN scanner is opened
        // This scenario sets no 'DockerUI:Lan:Subnet', so the dialog opens with an empty field: a scan is
        // asked for, not configured, and nobody's idea of a home network is quietly assumed.
        var scan = await apps.OpenLanScannerAsync();
        // Then: the subnet field opens empty
        (await scan.SubnetField.InputValueAsync())
            .Should().BeEmpty("because nothing is saved to prefill, and no hidden default belongs in a field a person reads");

        // When: a scan is started with an empty subnet
        // The empty field is the api's default subnet - one default, stated in both places it is read. The
        // scan is stopped where it stands: what is checked here is what a scan changes, which is nothing.
        await scan.StartScanAsync(string.Empty);
        await scan.Status.GetByText("Looking for hosts")
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // Then: the run asks for the default subnet
        using var client = new ScenarioApiClient(environment);
        var snapshot = await client.GetLanScanAsync(TestContext.Current.CancellationToken);
        snapshot.GetProperty("options").GetProperty("subnet").GetString()
            .Should().Be("192.168.1.0/24", "because an empty field means the default subnet the dialog names");

        // When: the scan is stopped where it stands
        await scan.CancelScanAsync();
        await scan.Status.GetByText("Scan stopped")
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // Then: nothing about the network was written to the settings
        (await environment.ReadSettingsAsync(TestContext.Current.CancellationToken))
            .Should().NotContain("Subnet", "because the network a scan looked at belongs to the run, not to the settings");
    }

    [Fact]
    public async Task Settings_reload_survives_a_truncated_settings_file()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        var original = await environment.ReadSettingsAsync(cancellationToken);

        // The observable is the subnet the scanner's dialog would be prefilled with: a settings response
        // has to echo a scalar a person can see, and nothing in this scenario writes one, so the baseline
        // answer is 'nothing' and a value that appears can only have come from the file.
        const string FirstSubnet = "10.44.0.0/24";
        const string RetrySubnet = "10.99.0.0/24";

        async Task WriteWithSubnetAsync(string subnet)
        {
            var settings = JsonNode.Parse(original)!.AsObject();
            settings["DockerUI"]!["Lan"] = new JsonObject { ["Subnet"] = subnet };
            await environment.WriteSettingsAsync(settings.ToJsonString() + Environment.NewLine, cancellationToken);
        }

        try
        {
            // When: a settings file with a subnet is written
            await WriteWithSubnetAsync(FirstSubnet);
            // Then: the running dashboard answers with it
            await WaitForConfiguredSubnetAsync(FirstSubnet, "The first settings write was never applied", cancellationToken);

            // When: the file is cut off mid-write
            // A truncated file is what a reload racing an in-place save hits: the document
            // is unparsable (InvalidDataException), not only locked. The monitor must
            // swallow that, keep the last good settings, and leave the new write time
            // unrecorded so the next cycle retries the reload.
            await environment.WriteSettingsAsync(original[..(original.Length / 2)], cancellationToken);

            // Then: the next cycle keeps the last good settings
            // More than one monitor cycle (the scenario's PollIntervalSeconds is 2), so the
            // failed reload above has certainly been attempted before the retry is written.
            await Task.Delay(TimeSpan.FromSeconds(12), cancellationToken);

            var answered = await WaitForConfiguredSubnetAsync(
                FirstSubnet, "A failed reload did not leave the last good settings in place", cancellationToken);

            // Then: and no poll ever answers the half-written file
            // The wait above only says the good value came back. This is the other half of what a failed
            // reload must do: the half-written document is never answered, not even for one poll cycle, so a
            // person editing settings by hand cannot be shown a settings state that was never in any file.
            answered.Should().OnlyContain(value => value == FirstSubnet,
                "because a file this build cannot read is not a settings change: the monitor keeps the last good settings rather than answering a fragment");

            // When: a new subnet is written after the bad file
            await WriteWithSubnetAsync(RetrySubnet);
            // Then: it is applied
            await WaitForConfiguredSubnetAsync(RetrySubnet, "The settings written after the truncated file were never applied", cancellationToken);
        }
        finally
        {
            // Restore the scenario's settings and wait for that reload too, so no later
            // test runs against a subnet nobody configured - the LAN tests read that field.
            await environment.WriteSettingsAsync(original, cancellationToken);
            await WaitForConfiguredSubnetAsync(null, "The restored appsettings were never reloaded", cancellationToken);
        }
    }

    /// <summary>
    /// The dashboard can still restart its own container: that is what the two <c>api/self</c> verbs are for,
    /// and the page no longer offers an item for it. No app list names the dashboard's own card (see
    /// <see cref="Dashboard_stack_is_hidden_by_default"/>), so those verbs resolve its key themselves - which is
    /// why the card verbs cannot take this job over.
    /// </summary>
    [Fact]
    public async Task The_dashboard_restarts_its_own_container_through_its_own_verb()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        const string Container = "docker-ui-e2e-basic";

        var startedAtBefore = await ContainerStartedAtAsync(Container, cancellationToken);

        using var client = new ScenarioApiClient(environment);

        // When: the dashboard is asked to restart itself
        // The restart takes down the container that is answering, so the request may never get an answer back.
        // If an answer does come, it is 204: the verb acts through the runtime and never looks the card up in
        // an app list. The container's start time is what the call is for, and it is asserted below.
        try
        {
            using var response = await client.RestartSelfAsync(cancellationToken);
            response.StatusCode.Should().Be(HttpStatusCode.NoContent,
                "because the verb answers on the runtime's doing, not on a card the grid was served");
        }
        catch (HttpRequestException)
        {
        }
        catch (TaskCanceledException)
        {
        }

        // Then: the container really restarted
        var startedAtAfter = await WaitUntilContainerStartedAtChangesAsync(
            Container,
            startedAtBefore,
            cancellationToken);
        await WaitForDashboardApiAsync(environment.BaseUrl, cancellationToken);

        startedAtAfter
            .Should().NotBe(startedAtBefore, "because the self verb restarts the dashboard's own container");
    }

    /// <summary>
    /// The subnet the running configuration offers the scanner's dialog, or null when it offers none.
    /// Read from the settings api rather than the file because the claim is about what the running
    /// dashboard applies, which is what the dialog would show.
    /// </summary>
    async Task<string?> GetConfiguredSubnetAsync(CancellationToken cancellationToken)
    {
        using var client = new ScenarioApiClient(environment);
        var settings = await client.GetSettingsAsync(cancellationToken);

        return settings.TryGetProperty("lan", out var lan)
                && lan.ValueKind == JsonValueKind.Object
                && lan.TryGetProperty("subnet", out var subnet)
                && subnet.ValueKind == JsonValueKind.String
            ? subnet.GetString()
            : null;
    }

    /// <summary>
    /// Waits for the settings api to report <paramref name="subnet"/> and returns every value it saw while
    /// waiting: a settings-file edit only takes effect once the app-state monitor reloads it, one poll cycle
    /// later, and what was answered in between is part of what a reload must get right.
    /// </summary>
    async Task<IReadOnlyList<string?>> WaitForConfiguredSubnetAsync(string? subnet, string waitedFor, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        var observed = new List<string?>();

        while (true)
        {
            var current = await GetConfiguredSubnetAsync(cancellationToken);
            observed.Add(current);
            if (string.Equals(current, subnet, StringComparison.Ordinal))
                return observed;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"{waitedFor}; the subnet is still '{current ?? "none"}'.");

            await Task.Delay(500, cancellationToken);
        }
    }

    static async Task WaitForDashboardApiAsync(Uri baseUrl, CancellationToken cancellationToken)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var settingsUrl = new Uri(baseUrl, "api/settings");
        var deadline = DateTime.UtcNow.AddSeconds(DashboardRestartTimeoutSeconds);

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
                throw new TimeoutException($"The dashboard at {baseUrl} did not come back within {DashboardRestartTimeoutSeconds}s.");

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }
    }

    /// <summary>
    /// Waits until the container reports a new start time. The call that asks for a restart is answered by the
    /// container that is about to stop, so its response says nothing; the start time does.
    /// </summary>
    static async Task<string> WaitUntilContainerStartedAtChangesAsync(
        string containerName,
        string previousStartedAt,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(DashboardRestartTimeoutSeconds);

        while (true)
        {
            var startedAt = await ContainerStartedAtAsync(containerName, cancellationToken);

            if (startedAt != previousStartedAt)
                return startedAt;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"Container {containerName} was not restarted within {DashboardRestartTimeoutSeconds}s.");

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }
    }
}
