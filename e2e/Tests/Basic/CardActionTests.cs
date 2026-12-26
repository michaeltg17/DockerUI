using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using Xunit;
using static E2E.Tests.Basic.ScenarioTestHelpers;

namespace E2E.Tests.Basic;

/// <summary>
/// What a card does and what it offers: start, stop, restart, the menu that disables what the runtime
/// cannot do to this card, the progress bar that says an action is in flight, and the url that opens in a
/// new tab. A right-click belongs to the surface under the pointer, not to whichever component happens to
/// nest the handler - React bubbles a portal's events up the component tree, and a card's menu must not
/// answer for the page behind it.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class CardActionTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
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

    /// <summary>How long to let a context menu answer a click before claiming none opened.</summary>
    const int ContextMenuSettleMs = 250;

    [Fact]
    public async Task Right_clicking_inside_a_dialog_opens_no_context_menu()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

        // When: a card's logs dialog is open
        // The report is about a dialog: a right-click in a stack's logs (or the double right-click
        // of selecting a word) opened the menu of the area the dialog was opened *from*. The dialog
        // is the thing being looked at, and a menu for the page behind it answers a question nobody
        // asked - and takes the click that was meant for the dialog.
        var cardMenu = await apps.OpenCardMenuAsync("web-stack");
        await AppsPage.MenuItem(cardMenu, "View logs").ClickAsync();

        var logs = await apps.OpenLogsDialogAsync("web-stack logs");

        // Then: a right-click inside it opens no menu of the page behind
        await logs.Root.ClickAsync(new LocatorClickOptions { Button = MouseButton.Right });
        await AssertNoContextMenuOpensAsync(apps, "web-stack", "a single right-click in the logs panel");

        // When: the same panel is right-clicked twice, as when selecting a word
        await logs.Root.ClickAsync(new LocatorClickOptions { Button = MouseButton.Right, ClickCount = 2 });
        // Then: that opens no menu either
        await AssertNoContextMenuOpensAsync(apps, "web-stack", "a double right-click in the logs panel");
    }

    [Fact]
    public async Task Right_clicking_the_apps_area_still_opens_the_dashboard_menu()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // When: an empty part of the apps area is right-clicked
        // The other side of the same rule: the apps area is the dashboard menu's trigger zone, and
        // nothing about a dialog's edge should cost a right-click on an empty part of that zone.
        var menu = await apps.OpenDashboardMenuAsync();
        // Then: that area answers with the dashboard's own menu
        (await AppsPage.MenuItem(menu, "Add shortcut").IsVisibleAsync())
            .Should().BeTrue("because the apps area still answers a right-click with its own menu");
    }

    /// <summary>
    /// Asserts that no context menu is open. The pause first: a menu that opens does so in the frame
    /// after the click, so without it "nothing opened" would be a race rather than a result.
    /// </summary>
    static async Task AssertNoContextMenuOpensAsync(AppsPage apps, string appName, string gesture)
    {
        await apps.Page.WaitForTimeoutAsync(ContextMenuSettleMs);

        (await apps.DashboardMenu.IsVisibleAsync())
            .Should().BeFalse($"because {gesture} is not a request for the dashboard's actions");
        (await apps.CardMenu(appName).IsVisibleAsync())
            .Should().BeFalse($"because {gesture} is not a request for that card's actions");
    }

    [Fact]
    public async Task Context_menu_of_running_app_disables_start()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

        // When: the running card's menu is opened
        var menu = await apps.OpenCardMenuAsync("web-stack");
        // Then: it offers only what the runtime can do to a running app
        (await AppsPage.MenuItem(menu, "Start").IsDisabledAsync()).Should().BeTrue();
        (await AppsPage.MenuItem(menu, "Stop").IsDisabledAsync()).Should().BeFalse();
        (await AppsPage.MenuItem(menu, "Restart").IsDisabledAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task Context_menu_of_stopped_app_disables_stop_and_restart()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("stopped-stack", AppsPage.StoppedState);

        // When: the stopped card's menu is opened
        var menu = await apps.OpenCardMenuAsync("stopped-stack");
        // Then: it offers only what a stopped app can take
        (await AppsPage.MenuItem(menu, "Start").IsDisabledAsync()).Should().BeFalse();
        (await AppsPage.MenuItem(menu, "Stop").IsDisabledAsync()).Should().BeTrue();
        (await AppsPage.MenuItem(menu, "Restart").IsDisabledAsync()).Should().BeTrue("because restarting a stopped app would only start it");
    }

    [Fact]
    public async Task Stop_then_start_transitions_state()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);

        // When: the card is stopped from its own menu
        var menu = await apps.OpenCardMenuAsync("solo-stack");
        await AppsPage.MenuItem(menu, "Stop").ClickAsync();
        await apps.WaitForStateAsync("solo-stack", AppsPage.StoppedState);
        // The monitor can push the stopped state before the stop POST's response
        // settles, and the card keeps its menu items disabled while a start/stop
        // is in flight - so the card must go idle before its menu is read.
        // A_card_keeps_its_menu_disabled_while_its_action_is_still_in_flight produces that window
        // on purpose and asserts what is true inside it; this test only declines to read a menu
        // during it.
        await apps.WaitForCardIdleAsync("solo-stack");

        // When: its menu is opened again once the card is idle
        menu = await apps.OpenCardMenuAsync("solo-stack");
        // Then: it offers Start and not Stop
        (await AppsPage.MenuItem(menu, "Start").IsDisabledAsync()).Should().BeFalse();
        (await AppsPage.MenuItem(menu, "Stop").IsDisabledAsync()).Should().BeTrue();
        // When: the card is started from that menu
        await AppsPage.MenuItem(menu, "Start").ClickAsync();
        // Then: the card reports itself running again
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);
    }

    /// <summary>
    /// The race that makes a menu read wrong: the monitor pushes the new state over the hub before the
    /// browser's own start/stop call has settled, so the card shows the new state <em>and</em> keeps its
    /// menu items disabled. That is the correct answer while a verb is in flight - a second one would act
    /// on containers the first is still acting on - and it is why a test must not read a menu in that
    /// window (<c>Stop_then_start_transitions_state</c>).
    /// </summary>
    /// <remarks>
    /// The window is a few milliseconds wide on a healthy machine, so this one is produced rather than
    /// hoped for: the stop happens from outside the browser, and the browser's copy of that request is
    /// answered only after the push has arrived. Both halves are then asserted - the menu is disabled while
    /// the call is open, and answers normally once it is not - and the progress bar is checked first so the
    /// test cannot pass by having missed the window entirely.
    /// </remarks>
    [Fact]
    public async Task A_card_keeps_its_menu_disabled_while_its_action_is_still_in_flight()
    {
        // How long the page's own stop request stays open after the dashboard has been told the app
        // stopped. The assertions run inside it; a window this wide is not what the product asks of
        // anyone, only the time this test needs to read a menu.
        const int InFlightWindowMs = 4_000;

        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);

        await apps.Page.RouteAsync("**/apps/stop**", async route =>
        {
            // The verb happens for real, from here; the page's own request is answered only after the
            // hub push has had time to reach it.
            using var client = new ScenarioApiClient(environment);
            using var response = await client.StopAppAsync("Docker:solo-stack", cancellationToken);
            response.EnsureSuccessStatusCode();

            await Task.Delay(InFlightWindowMs, cancellationToken);
            await route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 200,
                Body = "{}",
                Headers = new Dictionary<string, string> { ["content-type"] = "application/json" },
            });
        });

        // When: the card is stopped from the page while that request is deliberately held open
        var menu = await apps.OpenCardMenuAsync("solo-stack");
        await AppsPage.MenuItem(menu, "Stop").ClickAsync();

        // The push, not the response: the card shows the app stopped while the page's call is still open.
        await apps.WaitForStateAsync("solo-stack", AppsPage.StoppedState);

        // Then: the card shows the stop as still in flight
        (await apps.CardProgressBar("solo-stack").CountAsync())
            .Should().BeGreaterThan(0, "because the page's own stop request is still open");

        // Then: and its menu is disabled while that call is open
        var busyMenu = await apps.OpenCardMenuAsync("solo-stack");
        (await AppsPage.MenuItem(busyMenu, "Start").IsDisabledAsync())
            .Should().BeTrue("because a second verb would act on containers this one is still acting on");
        await apps.CloseMenuAsync(busyMenu);

        // When: the held request is allowed to settle
        // A window, not a state: once the call settles the same menu answers normally.
        await apps.WaitForCardIdleAsync("solo-stack");
        menu = await apps.OpenCardMenuAsync("solo-stack");
        // Then: the same menu answers normally again
        (await AppsPage.MenuItem(menu, "Start").IsDisabledAsync())
            .Should().BeFalse("because the card is idle again once the request has settled");
        await AppsPage.MenuItem(menu, "Start").ClickAsync();
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);
    }

    [Fact]
    public async Task Restart_restarts_the_app_containers()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("restart-stack", AppsPage.RunningState);

        var cancellationToken = TestContext.Current.CancellationToken;
        var startedAtBefore = await ContainerStartedAtAsync("restart-stack-web-1", cancellationToken);

        // When: the card is restarted from its menu
        var menu = await apps.OpenCardMenuAsync("restart-stack");
        await AppsPage.MenuItem(menu, "Restart").ClickAsync();

        // The app stays 'running' while its container restarts, so verify against the daemon.
        var startedAtAfter = startedAtBefore;
        var deadline = DateTime.UtcNow.AddSeconds(AppsPage.StateChangeTimeoutMs);
        while (DateTime.UtcNow < deadline &&
            string.Equals(startedAtAfter, startedAtBefore, StringComparison.Ordinal))
        {
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            startedAtAfter = await ContainerStartedAtAsync("restart-stack-web-1", cancellationToken);
        }

        // Then: the daemon reports a container that started later
        startedAtAfter.Should().NotBe(startedAtBefore, "because the restart action restarts the app's containers");
        await apps.WaitForStateAsync("restart-stack", AppsPage.RunningState);
    }

    [Fact]
    public async Task Starting_stopped_app_transitions_to_running()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("start-stack", AppsPage.StoppedState);

        // When: Start is clicked on a stopped card
        var menu = await apps.OpenCardMenuAsync("start-stack");
        (await AppsPage.MenuItem(menu, "Start").IsDisabledAsync()).Should().BeFalse();
        await AppsPage.MenuItem(menu, "Start").ClickAsync();
        // Then: the card reports itself running
        await apps.WaitForStateAsync("start-stack", AppsPage.RunningState);

        // Stop the app again so tests that expect its initial (stopped) state pass
        // regardless of execution order.
        menu = await apps.OpenCardMenuAsync("start-stack");
        await AppsPage.MenuItem(menu, "Stop").ClickAsync();
        await apps.WaitForStateAsync("start-stack", AppsPage.StoppedState);
    }

    [Fact]
    public async Task Progress_bar_shows_while_stopping_app()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);

        // When: the card is stopped from its menu
        var menu = await apps.OpenCardMenuAsync("solo-stack");
        await AppsPage.MenuItem(menu, "Stop").ClickAsync();

        // The progress bar is only rendered while the stop call is in flight. The
        // dashboard state flips on a broadcast that the server sends before it answers
        // the call, so once the app shows as stopped, allow a grace period for the
        // in-flight call (and the bar) to finish.
        var barSeen = false;
        var deadline = DateTime.UtcNow.AddSeconds(AppsPage.StateChangeTimeoutMs / 1000);
        var stoppedAt = DateTime.MinValue;
        while (DateTime.UtcNow < deadline)
        {
            if ((await apps.CardProgressBar("solo-stack").CountAsync()) > 0)
            {
                barSeen = true;
                break;
            }

            if (stoppedAt == DateTime.MinValue &&
                (await apps.CardInState("solo-stack", AppsPage.StoppedState).CountAsync()) > 0)
            {
                stoppedAt = DateTime.UtcNow;
            }

            if (stoppedAt != DateTime.MinValue &&
                DateTime.UtcNow - stoppedAt > TimeSpan.FromSeconds(5))
            {
                break;
            }

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        // Then: the card drew an in-flight bar while the stop was in flight
        barSeen.Should().BeTrue("because the app icon shows a progress bar while the app stops");
        await apps.WaitForStateAsync("solo-stack", AppsPage.StoppedState);

        // Start the app again so tests that expect its initial (running) state pass
        // regardless of execution order.
        menu = await apps.OpenCardMenuAsync("solo-stack");
        await AppsPage.MenuItem(menu, "Start").ClickAsync();
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);
    }

    [Fact]
    public async Task Hovering_stopped_app_shows_play_overlay_that_starts_it()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("start-stack", AppsPage.StoppedState);

        // When: a stopped card is hovered
        await apps.Card("start-stack").HoverAsync();

        var overlay = apps.CardPlayOverlay("start-stack");
        var opacity = string.Empty;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            opacity = await overlay.EvaluateAsync<string>("(el) => getComputedStyle(el).opacity");
            if (opacity == "1")
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        // Then: its play overlay is fully shown
        opacity.Should().Be("1", "because hovering a stopped app's card reveals its play overlay");

        // When: that overlay is clicked
        await overlay.ClickAsync();
        // Then: the app starts and no tab is opened
        await apps.WaitForStateAsync("start-stack", AppsPage.RunningState);
        context.Pages.Count.Should().Be(1, "because the app has no url to open");

        // Stop the app again so tests that expect its initial (stopped) state pass
        // regardless of execution order.
        var menu = await apps.OpenCardMenuAsync("start-stack");
        await AppsPage.MenuItem(menu, "Stop").ClickAsync();
        await apps.WaitForStateAsync("start-stack", AppsPage.StoppedState);
    }

    [Fact]
    public async Task Clicking_card_with_url_opens_new_tab()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

        // When: a card that publishes a url is clicked
        // web-stack publishes 8081, so its card url is http://localhost:8081.
        var openedPage = await apps.Page.RunAndWaitForPopupAsync(() => apps.Card("web-stack").ClickAsync());

        // Then: a new tab opens on that url
        await openedPage.WaitForLoadStateAsync();
        openedPage.Url.Should().StartWith("http://localhost:8081");
        await openedPage.GetByText("Welcome to nginx!").WaitForAsync();
        await openedPage.CloseAsync();
    }

    [Fact]
    public async Task Middle_clicking_card_with_url_opens_new_tab()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

        // A wheel click on a scrollable page would start the browser's autoscroll
        // and swallow the click; the card prevents the mousedown default instead.
        // The window listener runs in the bubble phase, after the card's handler
        // has had its chance to call preventDefault.
        await apps.Page.EvaluateAsync(
            "() => { window.middlePrevented = false; addEventListener('mousedown', " +
            "(event) => { if (event.button === 1) window.middlePrevented = event.defaultPrevented; }); }");

        // When: that card is wheel-clicked
        // web-stack publishes 8081, so its card url is http://localhost:8081.
        var openedPage = await apps.Page.RunAndWaitForPopupAsync(
            () => apps.Card("web-stack").ClickAsync(new LocatorClickOptions { Button = MouseButton.Middle }));

        // Then: the new tab opens on the same url
        await openedPage.WaitForLoadStateAsync();
        openedPage.Url.Should().StartWith("http://localhost:8081", "because the app opens in a new tab");
        await openedPage.GetByText("Welcome to nginx!").WaitForAsync();
        await openedPage.CloseAsync();

        // Then: and the card suppressed the browser's autoscroll
        (await apps.Page.EvaluateAsync<bool>("() => window.middlePrevented"))
            .Should().BeTrue("because the wheel click suppresses the browser's autoscroll");
    }

    [Fact]
    public async Task Clicking_card_without_url_opens_nothing()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("e2e-standalone", AppsPage.RunningState);

        // When: a card with no url is clicked
        await apps.Card("e2e-standalone").ClickAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(1500), TestContext.Current.CancellationToken);

        // Then: nothing opens
        context.Pages.Count.Should().Be(1, "because the app has no url to open");
    }

    [Fact]
    public async Task Progress_bar_is_red_while_stopping_and_green_while_starting()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);

        var red = await PaletteColorAsync(apps, "bg-red-500");
        var green = await PaletteColorAsync(apps, "bg-green-500");
        red.Should().NotBeEmpty("because the page knows what a red fill is");
        red.Should().NotBe(green, "because red and green are different colors, so the two comparisons below can fail");

        // When: the card is stopped from its menu
        var menu = await apps.OpenCardMenuAsync("solo-stack");
        await AppsPage.MenuItem(menu, "Stop").ClickAsync();
        var stopColor = await CaptureProgressColorAsync(apps, "solo-stack", AppsPage.StoppedState);
        // Then: the bar it draws is red
        stopColor.Should().Be(red, "because the progress bar is red while the app stops");
        await apps.WaitForStateAsync("solo-stack", AppsPage.StoppedState);

        // When: the card is started from its menu
        menu = await apps.OpenCardMenuAsync("solo-stack");
        await AppsPage.MenuItem(menu, "Start").ClickAsync();
        var startColor = await CaptureProgressColorAsync(apps, "solo-stack", AppsPage.RunningState);
        // Then: the bar it draws is green
        startColor.Should().Be(green, "because the progress bar is green while the app starts");
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);
    }

    /// <summary>
    /// Returns the computed background color of an offscreen element carrying <paramref
    /// name="className"/>. The card's progress bar is styled by a Tailwind palette class, and a
    /// palette color is a name whose value the framework chooses: v3 wrote red-500 as
    /// <c>rgb(239, 68, 68)</c>, v4 writes it as <c>oklch(…)</c>. Asking the page for that one
    /// class is what lets this assert "the bar is red" without spelling a color space that the
    /// UI does not own.
    /// </summary>
    static async Task<string> PaletteColorAsync(AppsPage apps, string className)
    {
        return await apps.Page.EvaluateAsync<string>(
            """
            (cls) => {
              let probe = document.getElementById('e2e-color-probe');
              if (probe === null) {
                probe = document.createElement('span');
                probe.id = 'e2e-color-probe';
                probe.style.position = 'fixed';
                probe.style.left = '-10000px';
                document.body.append(probe);
              }
              probe.className = cls;
              return getComputedStyle(probe).backgroundColor;
            }
            """,
            className);
    }

    /// <summary>
    /// Waits for the app's in-flight progress bar and returns the computed background color of
    /// its fill. The bar is only rendered while the start/stop/restart call is in flight, so
    /// once the app reaches <paramref name="terminalState"/>, allow a grace period for the
    /// in-flight call (and the bar) to finish.
    /// </summary>
    static async Task<string> CaptureProgressColorAsync(AppsPage apps, string appName, string terminalState)
    {
        var bar = apps.CardProgressBar(appName);
        var deadline = DateTime.UtcNow.AddSeconds(AppsPage.StateChangeTimeoutMs / 1000);
        var terminalAt = DateTime.MinValue;

        while (DateTime.UtcNow < deadline)
        {
            if ((await bar.CountAsync()) > 0)
                return await bar.Locator("span").EvaluateAsync<string>("(el) => getComputedStyle(el).backgroundColor");

            if (terminalAt == DateTime.MinValue &&
                (await apps.CardInState(appName, terminalState).CountAsync()) > 0)
            {
                terminalAt = DateTime.UtcNow;
            }

            if (terminalAt != DateTime.MinValue &&
                DateTime.UtcNow - terminalAt > TimeSpan.FromSeconds(5))
            {
                break;
            }

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        return string.Empty;
    }
}
