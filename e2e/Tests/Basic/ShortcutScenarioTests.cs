using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using System.Net;
using System.Text.Json;
using Xunit;
using static E2E.Tests.Basic.ScenarioTestHelpers;

namespace E2E.Tests.Basic;

/// <summary>
/// Shortcuts: the links a person typed, added from the dialog, edited, renamed and deleted from the grid.
/// A shortcut is keyed by its name (<c>Shortcut:&lt;name&gt;</c>), which is why renaming one moves its
/// settings with it, and its url is normalized by the UI before it is sent and guarded by the API before it
/// is stored, so <c>host:port</c> works and a bare word does not.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class ShortcutScenarioTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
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

    [Fact]
    public async Task Add_shortcut_shows_it_as_a_card()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        const string name = "E2E Alpha";
        await apps.CreateShortcutAsync(name, "https://example.com/alpha");
        await apps.WaitForAppAsync(name);

        (await apps.CardInState(name, AppsPage.RunningState).CountAsync())
            .Should().Be(1, "because a shortcut has no containers and always reads as running");

        await apps.DeleteShortcutAsync(name);
    }

    [Fact]
    public async Task Shortcut_name_suggests_the_matching_icon()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // 'Radarr' is an app the built-in icon catalog knows, so the picker's 'Auto' button
        // offers its icon from the typed name alone - nothing is searched or clicked.
        const string name = "Radarr";
        await apps.CreateShortcutWithSuggestedIconAsync(name, "https://example.com/suggest", "radarr");
        await apps.WaitForAppAsync(name);

        (await apps.CardIconImage(name).GetAttributeAsync("src"))
            .Should().Be("/icons/radarr.svg", "because the suggested icon is the one stored with the shortcut");

        await apps.DeleteShortcutAsync(name);
    }

    [Fact]
    public async Task Shortcut_with_a_relative_url_is_rejected()
    {
        // The UI only offers absolute urls, so the api's own guard is checked against the
        // endpoint directly: a scheme-less url must be refused, not stored and later 404 on.
        var cancellationToken = TestContext.Current.CancellationToken;

        using var client = new ScenarioApiClient(environment);

        using var response = await client.CreateShortcutAsync(
            """{"name":"E2E Relative Url","url":"example.com/relative"}""", cancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "because a scheme-less url is not an absolute URL");
        (await response.Content.ReadAsStringAsync(cancellationToken))
            .Should().Contain("absolute URL", "because the problem details tell the caller what to fix");

        (await GetApiAppsAsync(client, cancellationToken))
            .Should().NotContain(app => app.DisplayName == "E2E Relative Url", "because a rejected shortcut is never stored");
    }

    [Fact]
    public async Task Shortcut_is_persisted_to_appsettings()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // A previous run's tests may have left shortcuts behind (and an older build's LAN scan put
        // its discoveries here too); drop them so this test starts from a known, shortcut-free state
        // (its end assertion is that removing the last shortcut prunes the section from the file).
        var cancellationToken = TestContext.Current.CancellationToken;

        using var client = new ScenarioApiClient(environment);

        foreach (var shortcutName in await GetShortcutNamesAsync(client, cancellationToken))
            await DeleteShortcutViaApiAsync(client, shortcutName, cancellationToken);

        const string name = "E2E Zeta";
        await apps.CreateShortcutAsync(name, "https://example.com/zeta");
        await apps.WaitForAppAsync(name);

        // Shortcuts live in the scenario's appsettings.json, bind-mounted into the dashboard.

        using (var document = JsonDocument.Parse(
                   await environment.ReadSettingsAsync(TestContext.Current.CancellationToken)))
        {
            var stored = document.RootElement
                .GetProperty("DockerUI")
                .GetProperty("Shortcuts")
                .EnumerateArray()
                .SingleOrDefault(element =>
                    element.TryGetProperty("Name", out var shortcutName) &&
                    string.Equals(shortcutName.GetString(), name, StringComparison.Ordinal));

            stored.ValueKind.Should().Be(JsonValueKind.Object, "because the shortcut is stored in appsettings");
            stored.GetProperty("Url").GetString().Should().Be("https://example.com/zeta");
        }

        await apps.DeleteShortcutAsync(name);

        using var after = JsonDocument.Parse(
            await environment.ReadSettingsAsync(TestContext.Current.CancellationToken));
        after.RootElement
            .GetProperty("DockerUI")
            .TryGetProperty("Shortcuts", out _)
            .Should().BeFalse("because the last shortcut was removed from appsettings");
    }

    [Fact]
    public async Task Edit_shortcut_updates_its_url()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        const string name = "E2E Beta";
        await apps.CreateShortcutAsync(name, "https://example.com/beta-1");
        await apps.WaitForAppAsync(name);

        var menu = await apps.OpenCardMenuAsync(name);
        await AppsPage.MenuItem(menu, "Edit").ClickAsync();

        var dialog = apps.ShortcutDialog($"Edit {name}");
        await dialog.WaitForAsync();

        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "URL", Exact = true })
            .FillAsync("https://example.com/beta-2");
        await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Save", Exact = true })
            .ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        var updated = await GetShortcutAsync(name, TestContext.Current.CancellationToken);
        updated.GetProperty("url").GetString().Should().Be("https://example.com/beta-2", "because the edit saved the new url");

        await apps.DeleteShortcutAsync(name);
    }

    [Fact]
    public async Task Edit_shortcut_renames_it()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        const string name = "E2E Delta";
        const string renamed = "E2E Delta Renamed";
        await apps.CreateShortcutAsync(name, "https://example.com/delta");
        await apps.WaitForAppAsync(name);

        var menu = await apps.OpenCardMenuAsync(name);
        await AppsPage.MenuItem(menu, "Edit").ClickAsync();

        var dialog = apps.ShortcutDialog($"Edit {name}");
        await dialog.WaitForAsync();

        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
            .FillAsync(renamed);
        await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Save", Exact = true })
            .ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        // The card is shown under the new name; the old name disappears.
        await apps.WaitForAppAsync(renamed);
        (await apps.Card(name).CountAsync()).Should().Be(0, "because the shortcut was renamed");

        var updated = await GetShortcutAsync(renamed, TestContext.Current.CancellationToken);
        updated.GetProperty("name").GetString().Should().Be(renamed, "because the edit saved the new name");

        await apps.DeleteShortcutAsync(renamed);
    }

    [Fact]
    public async Task Delete_shortcut_removes_its_card()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        const string name = "E2E Gamma";
        await apps.CreateShortcutAsync(name, "https://example.com/gamma");
        await apps.WaitForAppAsync(name);

        await apps.DeleteShortcutAsync(name);
        (await apps.Card(name).CountAsync()).Should().Be(0, "because the shortcut was deleted");
    }

    [Fact]
    public async Task Shortcut_icon_and_none_render_differently()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        using var client = new ScenarioApiClient(environment);
        var cancellationToken = TestContext.Current.CancellationToken;
        var icons = await client.GetIconsAsync(cancellationToken);
        var iconPath = icons
            .EnumerateArray()
            .Select(element => element.GetString())
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        iconPath.Should().NotBeNull("because the dashboard ships built-in app icons");

        const string withIcon = "E2E Delta";
        await apps.CreateShortcutAsync(withIcon, "https://example.com/delta", icon: iconPath);
        await apps.WaitForAppAsync(withIcon);
        (await apps.CardIconImage(withIcon).CountAsync())
            .Should().Be(1, "because the shortcut selected an icon");

        const string withoutIcon = "E2E Epsilon";
        await apps.CreateShortcutAsync(withoutIcon, "https://example.com/epsilon");
        await apps.WaitForAppAsync(withoutIcon);
        (await apps.CardIconImage(withoutIcon).CountAsync())
            .Should().Be(0, "because the shortcut selected no icon, so it falls back to initials");

        await apps.DeleteShortcutAsync(withIcon);
        await apps.DeleteShortcutAsync(withoutIcon);
    }

    [Fact]
    public async Task Add_shortcut_enables_create_for_a_protocolless_url()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        const string name = "E2E Protocolless";
        var menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "Add shortcut").ClickAsync();

        var dialog = apps.ShortcutDialog("Add shortcut");
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
            .FillAsync(name);
        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "URL", Exact = true })
            .FillAsync("example.com/protocolless");

        var create = dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Create", Exact = true });
        (await create.IsEnabledAsync())
            .Should().BeTrue("because a url without a scheme is completed to https before validation");

        await create.ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
        await apps.WaitForAppAsync(name);

        var shortcut = await GetShortcutAsync(name, TestContext.Current.CancellationToken);
        shortcut.GetProperty("url").GetString()
            .Should().Be("https://example.com/protocolless", "because the url is normalized to an absolute url");

        await apps.DeleteShortcutAsync(name);
    }

    [Fact]
    public async Task Add_shortcut_keeps_a_protocol_handler_url_as_is()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        const string name = "E2E Protocol";
        var menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "Add shortcut").ClickAsync();

        var dialog = apps.ShortcutDialog("Add shortcut");
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
            .FillAsync(name);
        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "URL", Exact = true })
            .FillAsync("obs://startstream");

        var create = dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Create", Exact = true });
        (await create.IsEnabledAsync())
            .Should().BeTrue("because a url with an explicit scheme is valid without the https prefix");

        await create.ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
        await apps.WaitForAppAsync(name);

        var shortcut = await GetShortcutAsync(name, TestContext.Current.CancellationToken);
        shortcut.GetProperty("url").GetString()
            .Should().Be("obs://startstream", "because an explicit scheme is kept, not https-prefixed");

        await apps.DeleteShortcutAsync(name);
    }

    [Fact]
    public async Task Shortcut_dialog_explains_why_create_is_disabled()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "Add shortcut").ClickAsync();

        var dialog = apps.ShortcutDialog("Add shortcut");
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        var create = dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Create", Exact = true });
        (await create.IsEnabledAsync())
            .Should().BeFalse("because the dialog opens with empty fields");

        // No error on first open: a field is only explained once the user has typed in
        // it or left it, and both fields validate independently.
        (await dialog.GetByText("Enter a name.", new LocatorGetByTextOptions { Exact = true }).CountAsync())
            .Should().Be(0, "because an untouched field shows no error");

        var name = dialog.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true });
        var url = dialog.GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "URL", Exact = true });

        // Leaving the empty name field explains why it is required.
        await name.BlurAsync();
        await dialog.GetByText("Enter a name.", new LocatorGetByTextOptions { Exact = true }).WaitForAsync(
            new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // Typing a valid name clears that hint.
        await name.FillAsync("E2E Hint");
        await dialog.GetByText("Enter a name.", new LocatorGetByTextOptions { Exact = true })
            .WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        // Typing into the empty url field explains why it is required (validate on input).
        await url.FillAsync("dfdfdf");
        await dialog
            .GetByText("Enter a valid URL, e.g. https://example.com or obs://startstream.", new LocatorGetByTextOptions { Exact = true })
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await create.IsEnabledAsync()).Should().BeFalse("because the url is still missing");

        // Typing a valid url clears it and enables Create.
        await url.FillAsync("https://example.com");
        await dialog
            .GetByText("Enter a valid URL, e.g. https://example.com or obs://startstream.", new LocatorGetByTextOptions { Exact = true })
            .WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
        (await create.IsEnabledAsync()).Should().BeTrue("because both fields are valid");

        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Cancel", Exact = true }).ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
    }

    [Fact]
    public async Task Shortcut_dialog_rejects_a_word_only_url()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "Add shortcut").ClickAsync();

        var dialog = apps.ShortcutDialog("Add shortcut");
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        var create = dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Create", Exact = true });

        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
            .FillAsync("Word Only");
        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "URL", Exact = true })
            .FillAsync("dfdfdf");

        // A bare word is not a usable url: the field explains why and Create stays disabled.
        await dialog
            .GetByText("Enter a valid URL, e.g. https://example.com or obs://startstream.", new LocatorGetByTextOptions { Exact = true })
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await create.IsEnabledAsync()).Should().BeFalse("because 'dfdfdf' has no domain");

        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Cancel", Exact = true }).ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
    }

    [Fact]
    public async Task Renaming_a_shortcut_keeps_its_place_in_the_order()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var cancellationToken = TestContext.Current.CancellationToken;
        const string shortcut = "E2E Order";
        await apps.CreateShortcutAsync(shortcut, "https://example.com/order");
        await apps.WaitForAppAsync(shortcut);

        using var client = new ScenarioApiClient(environment);

        // Pin the shortcut to the front with an explicit order so its position is user-defined.
        // The order is sent as card keys (the API's identity) while the grid shows the display
        // names, so a card whose title differs from what its runtime calls it cannot break the
        // assertion - and the shortcut's own key ('Shortcut:<name>') is asserted along the way.
        var apiApps = await GetApiAppsAsync(client, cancellationToken);
        var shortcutKey = $"Shortcut:{shortcut}";
        List<(string Key, string DisplayName, string Source)> orderedApps =
            [apiApps.First(app => app.Key == shortcutKey), .. apiApps.Where(app => app.Key != shortcutKey)];
        var pinned = orderedApps.Select(app => app.Key).ToList();

        using var response = await client.SetAppOrderAsync(
            JsonSerializer.Serialize(new { order = pinned }), cancellationToken);
        response.IsSuccessStatusCode.Should().BeTrue("because the order endpoint accepts the pinned order");
        var expected = orderedApps.Select(app => app.DisplayName).ToList();
        await apps.WaitForCardOrderAsync(expected);

        // Rename the shortcut from its card; the pinned position must be preserved.
        const string renamed = "E2E Renamed";
        var menu = await apps.OpenCardMenuAsync(shortcut);
        await AppsPage.MenuItem(menu, "Edit").ClickAsync();

        var dialog = apps.ShortcutDialog($"Edit {shortcut}");
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
            .FillAsync(renamed);
        await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Save", Exact = true })
            .ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        var expectedAfterRename = new List<string> { renamed };
        expectedAfterRename.AddRange(expected.Skip(1));
        await apps.WaitForCardOrderAsync(expectedAfterRename);

        // Restore the scenario's defaults: delete the shortcut and clear the pinned order.
        await apps.DeleteShortcutAsync(renamed);

        using var clearResponse = await client.SetAppOrderAsync("""{"order":[]}""", cancellationToken);
        clearResponse.IsSuccessStatusCode.Should().BeTrue("because the order endpoint accepts an empty order");
    }

    [Fact]
    public async Task Shortcut_dialog_keeps_unsaved_changes_when_clicking_outside()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "Add shortcut").ClickAsync();

        var dialog = apps.ShortcutDialog("Add shortcut");
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // Without unsaved changes, clicking outside still closes the dialog.
        await apps.ClickDialogBackdropAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        // Once the user has typed a name, clicking outside must not discard it.
        menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "Add shortcut").ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
            .FillAsync("Outside click");

        await apps.ClickDialogBackdropAsync();

        (await dialog.CountAsync())
            .Should().Be(1, "because the dialog still holds the unsaved name");
        (await dialog
                .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
                .InputValueAsync())
            .Should().Be("Outside click", "because the field keeps its unsaved value");

        // An explicit close still discards the unsaved changes.
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Cancel", Exact = true }).ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
    }

    [Fact]
    public async Task Shortcut_dialog_shows_the_error_when_the_name_is_taken()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        const string name = "E2E Duplicate";
        await apps.CreateShortcutAsync(name, "https://example.com/first");

        var menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "Add shortcut").ClickAsync();

        var dialog = apps.ShortcutDialog("Add shortcut");
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
            .FillAsync(name);
        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "URL", Exact = true })
            .FillAsync("https://example.com/second");

        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Create", Exact = true }).ClickAsync();

        // The rejected create keeps the dialog open and shows the API's error message.
        var error = dialog.GetByRole(AriaRole.Alert);
        await error.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await error.InnerTextAsync())
            .Should()
            .Be($"A shortcut named '{name}' already exists.", "because the API reports the duplicate name");

        // Fixing the input clears the error and lets the user retry.
        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
            .FillAsync("E2E Duplicate 2");

        await error.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Create", Exact = true }).ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
        await apps.WaitForAppAsync("E2E Duplicate 2");

        await apps.DeleteShortcutAsync("E2E Duplicate 2");
        await apps.DeleteShortcutAsync(name);
    }

    [Fact]
    public async Task Edit_shortcut_renaming_onto_another_shortcuts_name_shows_the_error()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        const string name = "E2E Rename First";
        const string taken = "E2E Rename Second";
        await apps.CreateShortcutAsync(name, "https://example.com/rename-first");
        await apps.WaitForAppAsync(name);
        await apps.CreateShortcutAsync(taken, "https://example.com/rename-second");
        await apps.WaitForAppAsync(taken);

        var orderBefore = await apps.CardNamesAsync();

        var menu = await apps.OpenCardMenuAsync(name);
        await AppsPage.MenuItem(menu, "Edit").ClickAsync();

        var dialog = apps.ShortcutDialog($"Edit {name}");
        await dialog.WaitForAsync();

        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
            .FillAsync(taken);
        await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Save", Exact = true })
            .ClickAsync();

        // The edit dialog checks only that a name is not empty and a url is valid, so a name that is
        // already taken reaches the API and comes back as its conflict answer - the same error slot the
        // create case shows, and the dialog stays open with what was typed so it can be fixed.
        var error = dialog.GetByRole(AriaRole.Alert);
        await error.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await error.InnerTextAsync())
            .Should()
            .Be($"A shortcut named '{taken}' already exists.", "because the API reports the duplicate name");
        (await dialog
                .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
                .InputValueAsync())
            .Should()
            .Be(taken, "because a rejected save keeps what the person typed");

        // Nothing was written: the guard runs before the entry is re-keyed, so both cards keep their
        // names, their urls, and their place in the grid.
        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Cancel", Exact = true }).ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        await apps.WaitForAppAsync(name);
        await apps.WaitForAppAsync(taken);
        (await apps.CardNamesAsync())
            .Should()
            .Equal(orderBefore, "because a rejected rename leaves the card list and its order alone");
        (await GetShortcutAsync(name, TestContext.Current.CancellationToken))
            .GetProperty("url")
            .GetString()
            .Should()
            .Be("https://example.com/rename-first", "because the rejected rename changed nothing about the shortcut");

        await apps.DeleteShortcutAsync(name);
        await apps.DeleteShortcutAsync(taken);
    }

    async Task<JsonElement> GetShortcutAsync(string name, CancellationToken cancellationToken)
    {
        using var client = new ScenarioApiClient(environment);
        var shortcuts = await client.GetShortcutsAsync(cancellationToken);

        foreach (var element in shortcuts.EnumerateArray())
        {
            if (string.Equals(element.GetProperty("name").GetString(), name, StringComparison.Ordinal))
                return element.Clone();
        }

        throw new InvalidOperationException($"Shortcut '{name}' was not returned by the API.");
    }

    /// <summary>
    /// The names of every saved shortcut - the identity the shortcut endpoints and the
    /// settings section use, unlike the card list, which is keyed by card key.
    /// </summary>
    static async Task<IReadOnlyList<string>> GetShortcutNamesAsync(ScenarioApiClient client, CancellationToken cancellationToken)
    {
        var shortcuts = await client.GetShortcutsAsync(cancellationToken);

        return [.. shortcuts.EnumerateArray()
            .Select(element => element.GetProperty("name").GetString() ?? string.Empty)];
    }

    /// <summary>Deletes a shortcut through the API (the same endpoint the card's menu uses).</summary>
    static async Task DeleteShortcutViaApiAsync(ScenarioApiClient client, string name, CancellationToken cancellationToken)
    {
        using var response = await client.DeleteShortcutAsync(name, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}
