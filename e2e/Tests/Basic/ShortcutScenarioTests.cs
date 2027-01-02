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
    /// collection fixture - one dashboard and its demo stacks for the whole run - and the settings file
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
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // When: a shortcut is added through its dialog
        const string name = "E2E Alpha";
        await apps.CreateShortcutAsync(name, "https://example.com/alpha");
        await apps.WaitForAppAsync(name);

        // Then: its card is on the grid, and reads as running
        (await apps.CardInState(name, AppsPage.RunningState).CountAsync())
            .Should().Be(1, "because a shortcut has no containers and always reads as running");

        await apps.DeleteShortcutAsync(name);
    }

    [Fact]
    public async Task Shortcut_name_suggests_the_matching_icon()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // When: a shortcut is added with the name a catalog entry has
        // 'Radarr' is an app the built-in icon catalog knows, so the picker's 'Auto' button
        // offers its icon from the typed name alone - nothing is searched or clicked.
        const string name = "Radarr";
        await apps.CreateShortcutWithSuggestedIconAsync(name, "https://example.com/suggest", "radarr");
        await apps.WaitForAppAsync(name);

        // Then: the card it made carries that icon
        (await apps.CardIconImage(name).GetAttributeAsync("src"))
            .Should().Be("/icons/radarr.svg", "because the suggested icon is the one stored with the shortcut");

        await apps.DeleteShortcutAsync(name);
    }

    [Fact]
    public async Task Shortcut_with_a_relative_url_is_rejected()
    {
        // The UI only offers absolute urls, so the api's own guard is checked against the
        // endpoint directly: a scheme-less url must be refused, not stored and later 404 on.
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;

        using var client = new ScenarioApiClient(environment);

        // When: a shortcut is created with a scheme-less url
        using var response = await client.CreateShortcutAsync(
            """{"name":"E2E Relative Url","url":"example.com/relative"}""", cancellationToken);

        // Then: the api refuses it and says what to fix
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "because a scheme-less url is not an absolute URL");
        (await response.Content.ReadAsStringAsync(cancellationToken))
            .Should().Contain("absolute URL", "because the problem details tell the caller what to fix");

        // Then: and no such shortcut is stored
        (await GetApiAppsAsync(client, cancellationToken))
            .Should().NotContain(app => app.DisplayName == "E2E Relative Url", "because a rejected shortcut is never stored");
    }

    [Fact]
    public async Task Shortcut_is_persisted_to_appsettings()
    {
        // Given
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

        // When: a shortcut is added through its dialog
        const string name = "E2E Zeta";
        await apps.CreateShortcutAsync(name, "https://example.com/zeta");
        await apps.WaitForAppAsync(name);

        // Then: the settings file holds it, with the url that was typed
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

        // When: that shortcut is deleted
        await apps.DeleteShortcutAsync(name);

        // Then: the file has no shortcuts section left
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
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        const string name = "E2E Beta";
        await apps.CreateShortcutAsync(name, "https://example.com/beta-1");
        await apps.WaitForAppAsync(name);

        // When: its url is changed in the dialog
        var dialog = await apps.OpenAddEditShortcutDialogAsync(name);

        await dialog.UrlField
            .FillAsync("https://example.com/beta-2");
        await dialog.SubmitButton
            .ClickAsync();
        await dialog.WaitClosedAsync();

        // Then: the api answers with the new url
        var updated = await GetShortcutAsync(name, TestContext.Current.CancellationToken);
        updated.GetProperty("url").GetString().Should().Be("https://example.com/beta-2", "because the edit saved the new url");

        await apps.DeleteShortcutAsync(name);
    }

    [Fact]
    public async Task Edit_shortcut_renames_it()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        const string name = "E2E Delta";
        const string renamed = "E2E Delta Renamed";
        await apps.CreateShortcutAsync(name, "https://example.com/delta");
        await apps.WaitForAppAsync(name);

        // When: its name is changed in the dialog
        var dialog = await apps.OpenAddEditShortcutDialogAsync(name);

        await dialog.NameField
            .FillAsync(renamed);
        await dialog.SubmitButton
            .ClickAsync();
        await dialog.WaitClosedAsync();

        // Then: the card is titled by the new name, not the old
        // The card is shown under the new name; the old name disappears.
        await apps.WaitForAppAsync(renamed);
        (await apps.Card(name).CountAsync()).Should().Be(0, "because the shortcut was renamed");

        // Then: and the api knows it by that name
        var updated = await GetShortcutAsync(renamed, TestContext.Current.CancellationToken);
        updated.GetProperty("name").GetString().Should().Be(renamed, "because the edit saved the new name");

        await apps.DeleteShortcutAsync(renamed);
    }

    [Fact]
    public async Task Delete_shortcut_removes_its_card()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        const string name = "E2E Gamma";
        await apps.CreateShortcutAsync(name, "https://example.com/gamma");
        await apps.WaitForAppAsync(name);

        // When: the shortcut is deleted
        await apps.DeleteShortcutAsync(name);
        // Then: its card is gone
        (await apps.Card(name).CountAsync()).Should().Be(0, "because the shortcut was deleted");
    }

    [Fact]
    public async Task Shortcut_icon_and_none_render_differently()
    {
        // Given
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

        // When: a shortcut is created with an icon
        const string withIcon = "E2E Delta";
        await apps.CreateShortcutAsync(withIcon, "https://example.com/delta", icon: iconPath);
        await apps.WaitForAppAsync(withIcon);
        // Then: its card shows that icon
        (await apps.CardIconImage(withIcon).CountAsync())
            .Should().Be(1, "because the shortcut selected an icon");

        // When: another is created without one
        const string withoutIcon = "E2E Epsilon";
        await apps.CreateShortcutAsync(withoutIcon, "https://example.com/epsilon");
        await apps.WaitForAppAsync(withoutIcon);
        // Then: that card has no icon image
        (await apps.CardIconImage(withoutIcon).CountAsync())
            .Should().Be(0, "because the shortcut selected no icon, so it falls back to initials");

        await apps.DeleteShortcutAsync(withIcon);
        await apps.DeleteShortcutAsync(withoutIcon);
    }

    [Fact]
    public async Task Add_shortcut_enables_create_for_a_protocolless_url()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        const string name = "E2E Protocolless";
        var dialog = await apps.OpenAddEditShortcutDialogAsync();

        // When: a name and a scheme-less url are typed
        await dialog.NameField
            .FillAsync(name);
        await dialog.UrlField
            .FillAsync("example.com/protocolless");

        var submit = dialog.SubmitButton;
        // Then: Create is enabled, because the scheme is added first
        (await submit.IsEnabledAsync())
            .Should().BeTrue("because a url without a scheme is completed to https before validation");

        // When: the shortcut is created
        await submit.ClickAsync();
        await dialog.WaitClosedAsync();
        await apps.WaitForAppAsync(name);

        // Then: the stored url is the https-prefixed one
        var shortcut = await GetShortcutAsync(name, TestContext.Current.CancellationToken);
        shortcut.GetProperty("url").GetString()
            .Should().Be("https://example.com/protocolless", "because the url is normalized to an absolute url");

        await apps.DeleteShortcutAsync(name);
    }

    [Fact]
    public async Task Add_shortcut_keeps_a_protocol_handler_url_as_is()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        const string name = "E2E Protocol";
        var dialog = await apps.OpenAddEditShortcutDialogAsync();

        // When: a name and a protocol-handler url are typed
        await dialog.NameField
            .FillAsync(name);
        await dialog.UrlField
            .FillAsync("obs://startstream");

        var submit = dialog.SubmitButton;
        // Then: Create is enabled without any prefix
        (await submit.IsEnabledAsync())
            .Should().BeTrue("because a url with an explicit scheme is valid without the https prefix");

        // When: the shortcut is created
        await submit.ClickAsync();
        await dialog.WaitClosedAsync();
        await apps.WaitForAppAsync(name);

        // Then: the url is kept exactly as it was typed
        var shortcut = await GetShortcutAsync(name, TestContext.Current.CancellationToken);
        shortcut.GetProperty("url").GetString()
            .Should().Be("obs://startstream", "because an explicit scheme is kept, not https-prefixed");

        await apps.DeleteShortcutAsync(name);
    }

    [Fact]
    public async Task Shortcut_dialog_explains_why_create_is_disabled()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // When: the dialog is opened with nothing typed
        var dialog = await apps.OpenAddEditShortcutDialogAsync();

        // Then: Create is disabled and no untouched field explains itself
        var submit = dialog.SubmitButton;
        (await submit.IsEnabledAsync())
            .Should().BeFalse("because the dialog opens with empty fields");

        // No error on first open: a field is only explained once the user has typed in
        // it or left it, and both fields validate independently.
        (await dialog.FieldError(ShortcutDialog.MissingNameError).CountAsync())
            .Should().Be(0, "because an untouched field shows no error");

        var name = dialog.NameField;
        var url = dialog.UrlField;

        // When: the empty name field is left without typing
        // Leaving the empty name field explains why it is required.
        await name.BlurAsync();
        // Then: the field says why it is required
        await dialog.FieldError(ShortcutDialog.MissingNameError).WaitForAsync(
            new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // When: a valid name is typed
        // Typing a valid name clears that hint.
        await name.FillAsync("E2E Hint");
        // Then: that hint is gone
        await dialog.FieldError(ShortcutDialog.MissingNameError)
            .WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        // When: a word that is not a url is typed
        // Typing into the empty url field explains why it is required (validate on input).
        await url.FillAsync("dfdfdf");
        // Then: the field says the url is invalid and Create stays disabled
        await dialog.FieldError(ShortcutDialog.InvalidUrlError)
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await submit.IsEnabledAsync()).Should().BeFalse("because the url is still missing");

        // When: a real url is typed
        // Typing a valid url clears it and enables Create.
        await url.FillAsync("https://example.com");
        // Then: the hint is gone and Create is enabled
        await dialog.FieldError(ShortcutDialog.InvalidUrlError)
            .WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
        (await submit.IsEnabledAsync()).Should().BeTrue("because both fields are valid");

        await dialog.CancelAsync();
        await dialog.WaitClosedAsync();
    }

    [Fact]
    public async Task Shortcut_dialog_rejects_a_word_only_url()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var dialog = await apps.OpenAddEditShortcutDialogAsync();

        var submit = dialog.SubmitButton;

        // When: a name and a bare word are typed
        await dialog.NameField
            .FillAsync("Word Only");
        await dialog.UrlField
            .FillAsync("dfdfdf");

        // Then: the url field says why it is not a url and Create stays disabled
        // A bare word is not a usable url: the field explains why and Create stays disabled.
        await dialog.FieldError(ShortcutDialog.InvalidUrlError)
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await submit.IsEnabledAsync()).Should().BeFalse("because 'dfdfdf' has no domain");

        await dialog.CancelAsync();
        await dialog.WaitClosedAsync();
    }

    [Fact]
    public async Task Renaming_a_shortcut_keeps_its_place_in_the_order()
    {
        // Given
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

        // When: the cards are put in a pinned order
        using var response = await client.SetAppOrderAsync(
            JsonSerializer.Serialize(new { order = pinned }), cancellationToken);
        // Then: the grid shows that order
        response.IsSuccessStatusCode.Should().BeTrue("because the order endpoint accepts the pinned order");
        var expected = orderedApps.Select(app => app.DisplayName).ToList();
        await apps.WaitForCardOrderAsync(expected);

        // When: the shortcut is renamed from its card
        // Rename the shortcut from its card; the pinned position must be preserved.
        const string renamed = "E2E Renamed";
        var dialog = await apps.OpenAddEditShortcutDialogAsync(shortcut);
        await dialog.NameField
            .FillAsync(renamed);
        await dialog.SubmitButton
            .ClickAsync();
        await dialog.WaitClosedAsync();

        // Then: the renamed card keeps the place it was given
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
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var dialog = await apps.OpenAddEditShortcutDialogAsync();

        // When: the backdrop is clicked with nothing typed
        // Without unsaved changes, clicking outside still closes the dialog.
        await apps.ClickDialogBackdropAsync();
        // Then: the dialog closes
        await dialog.WaitClosedAsync();

        // When: a name is typed and the backdrop clicked again
        // Once the user has typed a name, clicking outside must not discard it.
        var menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "Add shortcut").ClickAsync();
        await dialog.Root.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        await dialog.NameField
            .FillAsync("Outside click");

        await apps.ClickDialogBackdropAsync();

        // Then: the dialog is still open, holding what was typed
        (await dialog.Root.CountAsync())
            .Should().Be(1, "because the dialog still holds the unsaved name");
        (await dialog.NameField
                .InputValueAsync())
            .Should().Be("Outside click", "because the field keeps its unsaved value");

        // When: the dialog is closed with Cancel
        // An explicit close still discards the unsaved changes.
        await dialog.CancelAsync();
        await dialog.WaitClosedAsync();
    }

    [Fact]
    public async Task Shortcut_dialog_shows_the_error_when_the_name_is_taken()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        const string name = "E2E Duplicate";
        await apps.CreateShortcutAsync(name, "https://example.com/first");

        var dialog = await apps.OpenAddEditShortcutDialogAsync();

        await dialog.NameField
            .FillAsync(name);
        await dialog.UrlField
            .FillAsync("https://example.com/second");

        // When: the taken name is submitted
        await dialog.SubmitButton.ClickAsync();

        // Then: the dialog stays open and shows the api's reason
        // The rejected create keeps the dialog open and shows the API's error message.
        var error = dialog.Root.GetByRole(AriaRole.Alert);
        await error.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await error.InnerTextAsync())
            .Should()
            .Be($"A shortcut named '{name}' already exists.", "because the API reports the duplicate name");

        // When: the name is fixed and submitted again
        // Fixing the input clears the error and lets the user retry.
        await dialog.NameField
            .FillAsync("E2E Duplicate 2");

        // Then: the error is gone and the shortcut is made
        await error.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
        await dialog.SubmitButton.ClickAsync();
        await dialog.WaitClosedAsync();
        await apps.WaitForAppAsync("E2E Duplicate 2");

        await apps.DeleteShortcutAsync("E2E Duplicate 2");
        await apps.DeleteShortcutAsync(name);
    }

    [Fact]
    public async Task Edit_shortcut_renaming_onto_another_shortcuts_name_shows_the_error()
    {
        // Given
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

        var dialog = await apps.OpenAddEditShortcutDialogAsync(name);

        // When: the other shortcut's name is typed and the form submitted
        await dialog.NameField
            .FillAsync(taken);
        await dialog.SubmitButton
            .ClickAsync();

        // Then: the conflict answers in the dialog, with the name kept
        // The edit dialog checks only that a name is not empty and a url is valid, so a name that is
        // already taken reaches the API and comes back as its conflict answer - the same error slot the
        // create case shows, and the dialog stays open with what was typed so it can be fixed.
        var error = dialog.Root.GetByRole(AriaRole.Alert);
        await error.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await error.InnerTextAsync())
            .Should()
            .Be($"A shortcut named '{taken}' already exists.", "because the API reports the duplicate name");
        (await dialog.NameField
                .InputValueAsync())
            .Should()
            .Be(taken, "because a rejected save keeps what the person typed");

        // Then: both shortcuts keep their names, urls and place in the grid
        // Nothing was written: the guard runs before the entry is re-keyed, so both cards keep their
        // names, their urls, and their place in the grid.
        await dialog.CancelAsync();
        await dialog.WaitClosedAsync();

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
