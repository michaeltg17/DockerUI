using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using System.Text.Json;
using Xunit;
using static E2E.Tests.Basic.ScenarioTestHelpers;

namespace E2E.Tests.Basic;

/// <summary>
/// A card's own settings: the name, url, icon and colour a person chooses for it. They are a merge patch
/// (RFC 7386) - a value writes one, null removes one, a member left out leaves the setting alone - and an
/// icon has three states rather than two: a path, an explicit "no icon" that suppresses the inference, and
/// no decision at all. The picker offers what the icon catalog holds, including the icon a stack name or
/// an image already implies.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class EditDialogAndIconPickerTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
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

    /// <summary>How long to wait for a settings write from the dashboard's container to reach the host.</summary>
    const int SettingsWriteTimeoutSeconds = 15;

    /// <summary>How often to re-read the settings file while waiting for such a write.</summary>
    const int SettingsWritePollDelayMs = 200;

    [Fact]
    public async Task Edit_dialog_changes_an_apps_name_icon_and_url()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

        // web-stack's own images decide its icon here and no published port is overridden, so the
        // card starts with what the dashboard resolves; the restore below has to give that back.
        var originalIcon = await GetAppIconAsync("web-stack", TestContext.Current.CancellationToken);
        originalIcon.Should().NotBeNull("because web-stack's images have built-in icons");

        // Change the display name, icon, and url from the app's own menu.
        await apps.OpenEditDialogAsync("web-stack");
        var dialog = apps.EditAppDialog("web-stack");
        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
            .FillAsync("My Stack");
        var icon = await apps.PickFirstIconAsync(dialog);
        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "URL", Exact = true })
            .FillAsync("example.org");
        await AppsPage.SaveEditAsync(dialog);

        // The card now shows the display name and the chosen icon; the project name is gone.
        await apps.Card("web-stack").WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
        await apps.WaitForAppAsync("My Stack");
        (await apps.CardInState("My Stack", AppsPage.RunningState).CountAsync()).Should().Be(1);
        (await apps.CardIconImage("My Stack").GetAttributeAsync("src")).Should().Be(icon);

        // The url override is resolved by the API.
        using var client = new ScenarioApiClient(environment);
        var appList = await client.GetAppsAsync(TestContext.Current.CancellationToken);
        var renamed = appList.EnumerateArray()
            .Single(app => app.GetProperty("name").GetString() == "web-stack");
        renamed.GetProperty("url").GetString().Should().Be("https://example.org");

        // The three answers the card now gives are all its own settings: the name, the icon and
        // the url are stored as overrides, under the card key.
        var stored = await WaitForAppEntryAsync(
            "Docker:web-stack", entry => entry?.TryGetProperty("Url", out _) == true,
            "the name, icon and url were saved as overrides", TestContext.Current.CancellationToken);
        stored!.Value.GetProperty("Name").GetString().Should().Be("My Stack");
        stored.Value.GetProperty("Icon").GetString().Should().Be(icon);
        stored.Value.GetProperty("Url").GetString().Should().Be("https://example.org");

        // Restore the card by taking back what was set: an empty name and url and 'Auto' in the
        // picker are removals, not values, so nothing of this test survives in the settings file.
        await apps.OpenEditDialogAsync("My Stack");
        var restore = apps.EditAppDialog("My Stack");
        await restore
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
            .FillAsync("");
        await apps.ChooseIconStateAsync(restore, "Auto");
        await restore
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "URL", Exact = true })
            .FillAsync("");
        await AppsPage.SaveEditAsync(restore);

        // The card shows the icon its own images resolve again, and the settings file holds no
        // entry for it: an untouched form writes no override.
        await apps.WaitForAppAsync("web-stack");
        await apps.CardIconImage("web-stack").WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = AppsPage.StateChangeTimeoutMs });
        (await apps.CardIconImage("web-stack").GetAttributeAsync("src"))
            .Should().Be(originalIcon, "because 'Auto' gives the card back the icon its images resolve");
        (await WaitForAppEntryAsync(
            "Docker:web-stack", entry => entry is null,
            "every override was taken back", TestContext.Current.CancellationToken))
            .Should().BeNull("because clearing every field leaves nothing behind for the next test");
    }

    [Fact]
    public async Task Edit_dialog_tells_no_icon_apart_from_the_auto_icon()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

        var cancellationToken = TestContext.Current.CancellationToken;

        // web-stack's containers match the built-in icon catalog, so the card shows a
        // resolved icon while no override is set.
        var autoIcon = await GetAppIconAsync("web-stack", cancellationToken);
        autoIcon.Should().NotBeNull("because web-stack's images have built-in icons");

        // The api says both what a card shows and what its operator set: with nothing set, the
        // override is null, which is the answer the edit dialog has to start from.
        var card = await GetAppDtoAsync("web-stack", cancellationToken);
        card.TryGetProperty("iconOverride", out var iconOverride)
            .Should().BeTrue("because 'no override' and 'no icon' are different answers the api has to tell apart");
        iconOverride.ValueKind.Should().Be(JsonValueKind.Null, "because the card follows its images while nothing is set");

        // 'None' is the operator's own answer, so it stays a setting of its own: it hides the
        // resolved icon and writes an explicit empty one, which is not the same as auto.
        await apps.OpenEditDialogAsync("web-stack");
        var dialog = apps.EditAppDialog("web-stack");
        var picker = apps.IconPicker();
        await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Choose icon", Exact = true })
            .ClickAsync();
        (await AppsPage.MarksIconStateAsync(picker, "Auto"))
            .Should().BeTrue("because the card follows its images while nothing overrides its icon");
        await picker
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "None", Exact = true })
            .ClickAsync();
        await AppsPage.SaveEditAsync(dialog);

        // The card drops the image (falling back to its initials tile) and the API reports no icon.
        await apps.CardIconImage("web-stack").WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
        (await GetAppIconAsync("web-stack", cancellationToken)).Should().BeNull();

        var entry = await WaitForAppEntryAsync(
            "Docker:web-stack", entry => entry?.TryGetProperty("Icon", out _) == true,
            "the explicit no-icon was written", cancellationToken);
        entry!.Value.GetProperty("Icon").GetString()
            .Should().Be(string.Empty, "because an explicit no-icon is kept apart from a card that follows its runtime");

        // Reopening the picker shows which of the two the card holds: 'None' is marked, 'Auto' is not.
        await apps.OpenEditDialogAsync("web-stack");
        var again = apps.EditAppDialog("web-stack");
        var againPicker = apps.IconPicker();
        await again
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Choose icon", Exact = true })
            .ClickAsync();
        (await AppsPage.MarksIconStateAsync(againPicker, "Auto")).Should().BeFalse();
        (await AppsPage.MarksIconStateAsync(againPicker, "None")).Should().BeTrue();

        // 'Auto' removes that setting instead of pinning the icon it would suggest: the member is
        // gone from the file and the card follows its images again.
        await againPicker
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Auto", Exact = true })
            .ClickAsync();
        await AppsPage.SaveEditAsync(again);

        await apps.CardIconImage("web-stack").WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = AppsPage.StateChangeTimeoutMs });
        (await apps.CardIconImage("web-stack").GetAttributeAsync("src"))
            .Should().Be(autoIcon, "because no override is what lets the runtime decide the icon again");
        (await WaitForAppEntryAsync(
            "Docker:web-stack", entry => entry is null,
            "the no-icon override was removed", cancellationToken))
            .Should().BeNull("because the card is left with no icon setting of any kind");
    }

    [Fact]
    public async Task Shortcut_icon_picker_filters_by_name_and_selects_an_icon()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "Add shortcut").ClickAsync();

        var dialog = apps.ShortcutDialog("Add shortcut");
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Choose icon", Exact = true })
            .ClickAsync();

        var picker = apps.Page.GetByRole(AriaRole.Dialog, new PageGetByRoleOptions { Name = "Choose an icon", Exact = true });
        await picker.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        await picker
            .GetByRole(AriaRole.Searchbox, new LocatorGetByRoleOptions { Name = "Search icons by name", Exact = true })
            .FillAsync("adguard");

        var icon = picker.Locator("img[src='/icons/adguard-home.svg']");
        await icon.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await icon.CountAsync()).Should().Be(1, "because 'adguard' only matches the adguard-home icon");
        (await picker.Locator("img").CountAsync()).Should().Be(1, "because the search filters the icon grid");

        await icon.ClickAsync();
        await picker.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        (await dialog.Locator("img[src='/icons/adguard-home.svg']").CountAsync())
            .Should().Be(1, "because the chosen icon is previewed next to the name and url fields");

        const string name = "E2E Picked Icon";
        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
            .FillAsync(name);
        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "URL", Exact = true })
            .FillAsync("https://example.com/picked");
        await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Create", Exact = true })
            .ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
        await apps.WaitForAppAsync(name);

        (await apps.CardIconImage(name).CountAsync())
            .Should().Be(1, "because the shortcut was created with its picked icon");

        await apps.DeleteShortcutAsync(name);
    }

    [Fact]
    public async Task Shortcut_icon_picker_auto_picks_the_icon_matching_the_name()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "Add shortcut").ClickAsync();

        var dialog = apps.ShortcutDialog("Add shortcut");
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // The picker offers the choice automatically: it asks the api to resolve the
        // icon from the shortcut's name, exactly as app cards resolve theirs.
        await dialog
            .GetByRole(AriaRole.Textbox, new LocatorGetByRoleOptions { Name = "Name", Exact = true })
            .FillAsync("AdGuard");

        await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Choose icon", Exact = true })
            .ClickAsync();

        var picker = apps.Page.GetByRole(AriaRole.Dialog, new PageGetByRoleOptions { Name = "Choose an icon", Exact = true });
        await picker.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        var auto = picker.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Auto", Exact = true });
        await auto
            .Locator("img[src='/icons/adguard-home.svg']")
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        await auto.ClickAsync();
        await picker.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        (await dialog.Locator("img[src='/icons/adguard-home.svg']").CountAsync())
            .Should().Be(1, "because the auto pick previews the matched icon in the dialog");

        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Cancel", Exact = true }).ClickAsync();
    }

    [Fact]
    public async Task App_icon_picker_auto_applies_the_icon_resolved_from_the_apps_images()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

        var cancellationToken = TestContext.Current.CancellationToken;

        // This test is about a card with no icon setting of its own. Another test may have taken
        // one back moments ago, and the dashboard applies a settings change on its next poll, so
        // the file is settled first and only then is the card read.
        await WaitForAppEntryAsync(
            "Docker:web-stack", entry => entry is null || !entry.Value.TryGetProperty("Icon", out _),
            "the card follows its images", cancellationToken);
        await apps.CardIconImage("web-stack").WaitForAsync(
            new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // What the card shows is what its containers' images resolve, and that is exactly what
        // 'Auto' stands for: the absence of an override. Which of the stack's two images wins is
        // not asserted - the card's own list order decides that, not this test.
        var cardIcon = await apps.CardIconImage("web-stack").GetAttributeAsync("src");
        cardIcon.Should().NotBeNull("because web-stack's images have built-in icons");

        await apps.OpenEditDialogAsync("web-stack");
        var dialog = apps.EditAppDialog("web-stack");

        await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Choose icon", Exact = true })
            .ClickAsync();

        var picker = apps.IconPicker();
        await picker.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // The picker resolves an icon from the card's images too, and offers it on the Auto button -
        // which is marked, because following the runtime is this card's current answer.
        var auto = picker.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Auto", Exact = true });
        await auto.Locator("img").WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await AppsPage.MarksIconStateAsync(picker, "Auto"))
            .Should().BeTrue("because nothing overrides this card's icon");

        await auto.ClickAsync();
        await picker.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        (await dialog.Locator($"img[src='{cardIcon}']").CountAsync())
            .Should().Be(1, "because Auto leaves no icon set, so the dialog shows what the card already shows");

        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Cancel", Exact = true }).ClickAsync();
    }

    [Fact]
    public async Task Icon_picker_keeps_its_size_while_the_search_filters_icons()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "Add shortcut").ClickAsync();

        var dialog = apps.ShortcutDialog("Add shortcut");
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Choose icon", Exact = true })
            .ClickAsync();

        var picker = apps.Page.GetByRole(AriaRole.Dialog, new PageGetByRoleOptions { Name = "Choose an icon", Exact = true });
        await picker.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // The picker opens with the full icon grid; the search filtering it down must not
        // make the dialog shrink.
        var heightBefore = await DialogHeightAsync(picker);

        await picker
            .GetByRole(AriaRole.Searchbox, new LocatorGetByRoleOptions { Name = "Search icons by name", Exact = true })
            .FillAsync("adguard");

        var cancellationToken = TestContext.Current.CancellationToken;
        var deadline = DateTime.UtcNow.AddMilliseconds(AppsPage.StateChangeTimeoutMs);
        while (await picker.Locator("img").CountAsync() != 1)
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("The icon picker did not filter to a single icon.");
            await Task.Delay(100, cancellationToken);
        }

        (await DialogHeightAsync(picker)).Should()
            .Be(heightBefore, "because the icon picker keeps the size it opened with");

        await picker
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "None", Exact = true })
            .ClickAsync();
        await picker.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
        await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Cancel", Exact = true })
            .ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
    }

    [Fact]
    public async Task Stack_names_resolve_icons_from_the_catalog()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        await apps.WaitForAppAsync("wavelog");
        await apps.WaitForAppAsync("adguard");

        // 'wavelog' matches its icon file name exactly.
        (await apps.CardIconImage("wavelog").GetAttributeAsync("src"))
            .Should().Be("/icons/wavelog.svg");

        // 'adguard' has no icon of its own, so it fuzzy-matches the 'adguard-home' icon.
        (await apps.CardIconImage("adguard").GetAttributeAsync("src"))
            .Should().Be("/icons/adguard-home.svg");
    }

    /// <summary>The icon the API reports for the given app, or null when it has none.</summary>
    async Task<string?> GetAppIconAsync(string name, CancellationToken cancellationToken)
    {
        using var client = new ScenarioApiClient(environment);
        var appList = await client.GetAppsAsync(cancellationToken);

        foreach (var element in appList.EnumerateArray())
        {
            if (string.Equals(element.GetProperty("name").GetString(), name, StringComparison.Ordinal))
                return element.GetProperty("icon").GetString();
        }

        throw new InvalidOperationException($"App '{name}' was not returned by the API.");
    }

    /// <summary>
    /// Waits for the card's entry in the scenario's settings file to be what the test just asked the
    /// dashboard for, and returns it: null once the card is left with no entry at all, which is what
    /// "no overrides" looks like there. The dashboard rewrites this file from its own container and the
    /// host sees a write a moment later, so an assertion about stored settings polls rather than
    /// reading once.
    /// </summary>
    async Task<JsonElement?> WaitForAppEntryAsync(
        string cardKey,
        Func<JsonElement?, bool> isExpected,
        string because,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(SettingsWriteTimeoutSeconds);

        while (true)
        {
            using var document = await environment.ReadSettingsDocumentAsync(cancellationToken);

            var match = ScenarioSettingsJson
                .Records(document.RootElement, "Apps")
                .SingleOrDefault(record =>
                    record.GetProperty(ScenarioSettingsJson.KeyMember).GetString() == cardKey);

            // No entry at all is not a value: a card with no settings is the state a test
            // asserts as often as one with them.
            JsonElement? entry = match.ValueKind == JsonValueKind.Undefined ? null : match;

            if (isExpected(entry))
                // Detached from the document it was read from: that one is disposed as soon as
                // this iteration ends, and the caller reads the entry after that.
                return entry.HasValue ? entry.Value.Clone() : null;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException(
                    $"The settings entry for '{cardKey}' never became what the test expected ({because}). " +
                    $"Last entry read: {entry?.GetRawText() ?? "<none>"}");

            await Task.Delay(SettingsWritePollDelayMs, cancellationToken);
        }
    }

    /// <summary>
    /// The card the api lists under this name, exactly as it serializes it. Detached from its
    /// document, so a caller can keep reading it; a card is addressed by name here only because
    /// these tests already name the card they are looking at.
    /// </summary>
    async Task<JsonElement> GetAppDtoAsync(string name, CancellationToken cancellationToken)
    {
        using var client = new ScenarioApiClient(environment);
        var appList = await client.GetAppsAsync(cancellationToken);

        var card = appList.EnumerateArray()
            .SingleOrDefault(element => string.Equals(element.GetProperty("name").GetString(), name, StringComparison.Ordinal));

        return card.ValueKind == JsonValueKind.Undefined
            ? throw new InvalidOperationException($"App '{name}' was not returned by the API.")
            : card.Clone();
    }
}
