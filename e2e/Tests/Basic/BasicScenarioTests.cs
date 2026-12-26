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
/// The dashboard's own frame: the top bar and its search box, the panel that scrolls on its own rather
/// than the page behind it, and the order a person drags the cards into. Every other test in this folder
/// is about something inside this frame, so these are the ones that keep the frame itself honest -
/// including a production page that says nothing to the browser console.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class BasicScenarioTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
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
    public async Task Shows_search_box()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // Then: the search box is on the page when it loads
        await apps.SearchBox.WaitForAsync();
        (await apps.SearchBox.IsVisibleAsync()).Should().BeTrue("because the search box must be visible on load");
    }

    [Fact]
    public async Task Search_bar_is_centered_in_the_header()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.SearchBox.WaitForAsync();

        // When: the box's position and the viewport width are measured
        var box = await apps.SearchBox.BoundingBoxAsync()
            ?? throw new InvalidOperationException("The search box has no bounding box.");

        var viewportWidth = await apps.Page.EvaluateAsync<int>("() => window.innerWidth");
        double searchCenter = box.X + (box.Width / 2.0);
        double expectedCenter = viewportWidth / 2.0;

        // Then: the bar sits in the middle of the header
        searchCenter
            .Should()
            .BeApproximately(expectedCenter, 4, "because the search bar is centered in the header");
    }

    [Fact]
    public async Task Maxing_a_dialog_scrollbar_does_not_scroll_the_page_behind()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var page = await context.NewPageAsync();

        // A short viewport so the apps panel behind the dialog has to scroll.
        await page.SetViewportSizeAsync(1280, 200);
        var apps = new AppsPage(page);
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // The apps panel (not the window) is the page's scroll container.
        var panel = page.Locator("main");
        (await panel.EvaluateAsync<long>("element => element.scrollHeight - element.clientHeight")).Should()
            .BeGreaterThan(0, "because the test needs a scrollable panel behind the dialog");

        // When: the icon picker is opened, its scrollbar maxed, and the wheel turned inside it
        // The icon picker is a dialog with its own tall scrollbar.
        var dialog = await apps.OpenEditDialogAsync("web-stack");
        var picker = await dialog.OpenIconPickerAsync();

        var pickerBox = await picker.Root.BoundingBoxAsync();
        pickerBox.Should().NotBeNull();

        // Max the picker's scrollbar, then wheel with the mouse inside it: the
        // dialog's scroll must not chain to the panel behind.
        var grid = picker.IconGrid;
        await grid.EvaluateAsync("element => { element.scrollTop = element.scrollHeight; }");
        var wheelX = (float)(pickerBox!.X + (pickerBox!.Width / 2));
        var wheelY = (float)(pickerBox!.Y + (pickerBox!.Height * 0.75));
        await page.Mouse.MoveAsync(wheelX, wheelY);
        var panelScrollBefore = await panel.EvaluateAsync<long>("element => element.scrollTop");
        await page.Mouse.WheelAsync(0, 400);
        await page.Mouse.WheelAsync(0, 400);
        // Then: the panel behind does not move
        (await panel.EvaluateAsync<long>("element => element.scrollTop")).Should()
            .Be(panelScrollBefore, "because the dialog's scrollbar is maxed and its scroll must not chain to the page");
    }

    [Fact]
    public async Task The_apps_panel_scrollbar_hugs_the_window_edge_and_only_appears_on_overflow()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var page = await context.NewPageAsync();

        // Wide enough for several card columns, short enough that the apps
        // overflow the panel.
        const int windowWidth = 1400;
        const int windowHeight = 200;
        await page.SetViewportSizeAsync(windowWidth, windowHeight);
        var apps = new AppsPage(page);
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // When: the panel's box and computed style are read
        var panel = page.Locator("main");
        var panelBox = await panel.BoundingBoxAsync();
        panelBox.Should().NotBeNull();

        // Then: the panel spans the window, so its scrollbar hugs the window edge
        // The scroll container spans the whole window: its scrollbar sits at the
        // window's right edge, not inside the centered content column.
        panelBox.X.Should().Be(0f, "because the scroll container starts at the window's left edge");
        (panelBox.X + panelBox.Width).Should()
            .BeGreaterThan(windowWidth - 1f, "because the scroll container spans the window, so its scrollbar hugs its right edge")
            .And.BeLessThanOrEqualTo(windowWidth, "because it must not overflow the window");

        // Then: the panel, not the page, is the scroll container
        // The panel, not the page, is the scroll container: it overflows at this
        // height while the document itself never does.
        (await panel.EvaluateAsync<long>("element => element.scrollHeight - element.clientHeight")).Should()
            .BeGreaterThan(0, "because the apps overflow the short panel");
        (await page.EvaluateAsync<long>("() => document.documentElement.scrollHeight - document.documentElement.clientHeight")).Should()
            .Be(0, "because the page itself must not scroll");

        // Then: the scrollbar appears only when the panel overflows
        // The scrollbar only appears when the panel overflows (auto, not scroll).
        (await panel.EvaluateAsync<string>("element => getComputedStyle(element).overflowY")).Should()
            .Be("auto", "because the scrollbar must only appear when a row of apps doesn't fit");

        // Then: its chrome follows the dashboard theme
        // The scrollbar chrome follows the dashboard theme instead of the
        // browser's always-light default: a themed thumb color and a track that
        // fades into the background.
        var scrollbarColor = await panel.EvaluateAsync<string>("element => getComputedStyle(element).scrollbarColor");
        scrollbarColor.Should().Contain("rgb(", "because the thumb color comes from the theme tokens");
        scrollbarColor.Should().Contain("rgba(0, 0, 0, 0)", "because the track fades into the page background");

        // When: the window is made tall enough that every row fits
        // The breathing room under the last row is a margin, which browsers leave
        // out of a scroll container's overflow: with every row fully visible, the
        // panel must not be scrollable at all (no scrollbar for padding alone).
        await page.SetViewportSizeAsync(windowWidth, 1200);
        // Then: the bottom margin alone raises no scrollbar
        (await panel.EvaluateAsync<long>("element => element.scrollHeight - element.clientHeight")).Should()
            .BeLessThanOrEqualTo(0, "because every row fits at this height, so the bottom margin alone must not raise a scrollbar");
    }

    /// <summary>
    /// The bar is a sticky overlay inside the panel it sits over, so a card travels *behind* it and the
    /// browser's own scroll (keyboard focus, in-page find) has to stop below it. Before this, the bar
    /// stood outside the scroll container and a card simply ended at its edge - which is the report: a
    /// row of cards looked cut off rather than passed under.
    /// </summary>
    [Fact]
    public async Task A_card_scrolled_to_the_top_stops_below_the_bar_rather_than_behind_it()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var page = await context.NewPageAsync();

        // Wide enough for several columns, short enough that the last row starts below the fold.
        const int windowHeight = 320;
        await page.SetViewportSizeAsync(1400, windowHeight);
        var apps = new AppsPage(page);
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var bar = apps.Header;
        var barBox = await bar.BoundingBoxAsync();
        barBox.Should().NotBeNull();

        // Then: the bar is sticky inside the panel it is pinned to
        // The bar belongs to the panel it is pinned to: that is what puts a scrolled card behind it.
        (await bar.EvaluateAsync<string>("element => getComputedStyle(element).position")).Should()
            .Be("sticky", "because the bar stays at the top of the panel it scrolls with");

        // Given
        var names = await apps.CardNamesAsync();
        names.Count.Should().BeGreaterThan(1, "because the scenario runs several demo stacks");
        var lastCard = apps.Card(names[^1]);
        var beforeBox = await lastCard.BoundingBoxAsync();
        beforeBox.Should().NotBeNull();
        beforeBox.Y.Should().BeGreaterThan(windowHeight, "because this test needs a card that starts below the fold");

        // When: the browser scrolls that card to the top of the panel
        // The same scroll the browser makes itself when that card is tabbed to or found in-page.
        await lastCard.EvaluateAsync("element => element.scrollIntoView({ block: 'start' });");
        // Then: the panel had to scroll for it
        (await apps.Main.EvaluateAsync<long>("element => element.scrollTop")).Should()
            .BeGreaterThan(0, "because that card was below the fold, so the panel had to scroll for it");

        // Then: and the card stops below the bar, not behind it
        var afterBox = await lastCard.BoundingBoxAsync();
        afterBox.Should().NotBeNull();
        afterBox.Y.Should()
            .BeGreaterThanOrEqualTo(barBox.Y + barBox.Height,
                "because the bar covers the top of the panel, so a card brought to its top must stop below the bar, not behind it");
    }

    [Fact]
    public async Task Search_filters_cards_by_name()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // When: a term that matches one card is typed
        await apps.SearchBox.FillAsync("web");
        // Then: only that card is left
        (await apps.Card("web-stack").CountAsync()).Should().Be(1);
        (await apps.Card("solo-stack").CountAsync()).Should().Be(0);

        // When: a term that matches nothing is typed
        await apps.SearchBox.FillAsync("zz-no-match");
        // Then: the page says there are no matches
        await apps.NoMatchesMessage("zz-no-match").WaitForAsync();

        // When: the box is cleared
        await apps.SearchBox.FillAsync(string.Empty);
        // Then: every card is back
        await apps.WaitForAppAsync("solo-stack");
    }

    [Fact]
    public async Task Production_page_emits_no_signalr_traces_to_the_console()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var page = await context.NewPageAsync();
        var apps = new AppsPage(page);
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // When: the page is left to finish its SignalR handshake
        // The SignalR handshake happens on page load; give it time to fully complete.
        await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        // Then: the console holds no SignalR traces
        var consoleTexts = (await page.ConsoleMessagesAsync())
            .Select(message => message.Text)
            .ToList();

        var signalrTraces = consoleTexts
            .Where(text =>
                text.Contains("HubConnection", StringComparison.Ordinal) ||
                text.Contains("WebSocket connected", StringComparison.Ordinal))
            .ToList();

        signalrTraces.Should().BeEmpty(
            "because the SignalR client logs only errors, so a healthy page keeps the console clean");
    }

    [Fact]
    public async Task Dragging_a_card_reorders_the_grid_and_persists_it()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var cancellationToken = TestContext.Current.CancellationToken;

        using var client = new ScenarioApiClient(environment);

        // The API lists exactly the cards the grid shows, in the grid's order, so pairing the
        // two by position gives each slot's card key - the identity the order endpoint and the
        // settings file use. Pairing by title would be ambiguous: two cards may legitimately
        // share a title, which is exactly what card keys exist to allow.
        var listed = await GetApiAppsAsync(client, cancellationToken);
        var names = await apps.CardNamesAsync();
        names.Count.Should().BeGreaterThan(1, "because the scenario runs several demo stacks");
        names.Should().Equal(listed.Select(app => app.DisplayName), "because the grid shows the visible list in its order");

        var first = names[0];
        var second = names[1];

        // When: the first card is dragged onto the second
        await apps.DragCardAsync(first, second);

        // Then: the grid reorders, with the dragged card in the hovered slot
        // The dragged card takes the hovered card's slot; the rest keep their relative order.
        var expected = new List<string> { second, first };
        expected.AddRange(names.Skip(2));
        await apps.WaitForCardOrderAsync(expected);

        // Then: the new order is written to the settings file
        // The new order is persisted in the scenario's appsettings, which the dashboard bind-mounts.
        var expectedKeys = new List<string> { listed[1].Key, listed[0].Key };
        expectedKeys.AddRange(listed.Skip(2).Select(app => app.Key));
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (true)
        {
            var persisted = false;

            try
            {
                using var document = JsonDocument.Parse(
                    await environment.ReadSettingsAsync(cancellationToken));

                var order = document.RootElement
                    .GetProperty("DockerUI")
                    .TryGetProperty("Order", out var stored) ? stored : default;

                if (order.ValueKind == JsonValueKind.Array)
                {
                    var storedKeys = order.EnumerateArray()
                        .Select(element => element.GetString() ?? string.Empty)
                        .ToList();

                    persisted = storedKeys.SequenceEqual(expectedKeys, StringComparer.Ordinal);
                }
            }
            catch (JsonException)
            {
                // The settings file is mid-rewrite; read it again.
            }

            if (persisted)
                break;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("The new card order was not persisted to appsettings.");

            await Task.Delay(200, cancellationToken);
        }

        // Then: the order survives a reload
        // The order survives a reload.
        await apps.Page.ReloadAsync();
        await apps.WaitForAppAsync("web-stack");
        await apps.WaitForCardOrderAsync(expected);

        // Restore the original layout so the other tests see the default arrangement.
        await apps.DragCardAsync(second, first);
        await apps.WaitForCardOrderAsync(names);

        // Clear the persisted order so the scenario's settings file is left as found.
        using var response = await client.SetAppOrderAsync("""{"order":[]}""", cancellationToken);
        response.IsSuccessStatusCode.Should().BeTrue("because the order endpoint accepts an empty order");

        deadline = DateTime.UtcNow.AddSeconds(10);

        while (true)
        {
            using var document = JsonDocument.Parse(
                await environment.ReadSettingsAsync(cancellationToken));

            if (!document.RootElement.GetProperty("DockerUI").TryGetProperty("Order", out _))
                break;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("The cleared order was not persisted to appsettings.");

            await Task.Delay(200, cancellationToken);
        }
    }

    [Fact]
    public async Task Dragging_a_card_shows_the_drop_position_indicator()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var names = await apps.CardNamesAsync();
        names.Count.Should().BeGreaterThan(1, "because the scenario runs several demo stacks");

        // When: a card is picked up and the drag held in flight
        // Playwright's DragToAsync runs the whole gesture at once, so the mid-drag
        // indicator is exercised with raw drag events that keep the drag in flight.
        await apps.BeginCardDragAsync(names[0]);

        // Then: the drop-position indicator appears
        await apps.DropIndicator.WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

        // When: the drag ends
        await apps.EndCardDragAsync(names[0]);

        // Then: the indicator is gone
        await apps.DropIndicator.WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Hidden });
    }
}
