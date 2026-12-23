using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// End-to-end tests against a DockerUI instance with default settings: one per app state,
/// search, the right-click action menu, state transitions, and opening apps.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed partial class BasicScenarioTests(BasicEnvironment environment, BrowserFixture browser) : IClassFixture<BasicEnvironment>
{
    /// <summary>How long to wait for the dashboard's own container to stop or come back.</summary>
    const int SelfActionTimeoutSeconds = 120;

    /// <summary>How long to wait for a settings write from the dashboard's container to reach the host.</summary>
    const int SettingsWriteTimeoutSeconds = 15;

    /// <summary>How often to re-read the settings file while waiting for such a write.</summary>
    const int SettingsWritePollDelayMs = 200;

    /// <summary>How long to let a context menu answer a click before claiming none opened.</summary>
    const int ContextMenuSettleMs = 250;

    /// <summary>How long to let a log search apply before claiming its answer is wrong.</summary>
    const int LogsSearchTimeoutSeconds = 15;

    /// <summary>How often to recount the log lines while waiting for a search's answer.</summary>
    const int LogsSearchPollDelayMs = 100;

    /// <summary>The byte bound one unit's log output may reach (the api's <c>LogTail.MaxUnitBytes</c>; the image is what is tested here, so the number is spelled out).</summary>
    const int MaxLogUnitBytes = 256 * 1024;
    /// <summary>How many leading characters of a read's newest line identify it in a terminal: fewer than a row of one, so the marker survives the wrapping of a long line.</summary>
    const int NewestLineMarkerLength = 40;

    [Fact]
    public async Task Uses_the_logo_as_favicon_in_light_and_dark_variants()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // The head declares one SVG favicon per color scheme, so the tab icon always
        // contrasts with the browser's theme.
        (await apps.FaviconLightLink.CountAsync()).Should().Be(1, "because the dashboard declares a favicon for light-themed browsers");
        (await apps.FaviconLightLink.GetAttributeAsync("href")).Should().Be("/favicon.svg");
        (await apps.FaviconDarkLink.CountAsync()).Should().Be(1, "because the dashboard declares a favicon for dark-themed browsers");
        (await apps.FaviconDarkLink.GetAttributeAsync("href")).Should().Be("/favicon-dark.svg");
        (await apps.FaviconIcoLink.CountAsync()).Should().Be(1, "because an ico fallback is declared for browsers without SVG support");

        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new HttpClient();

        var light = await FetchFaviconAsync(client, environment.BaseUrl, "favicon.svg", cancellationToken);
        var dark = await FetchFaviconAsync(client, environment.BaseUrl, "favicon-dark.svg", cancellationToken);

        // Both variants are the project's grid logo.
        light.Should().Contain(
            "<rect x=\"8\" y=\"2.8\" width=\"8\" height=\"2.4\" />",
            "because the favicon is the project's grid logo");
        dark.Should().Contain(
            "<rect x=\"8\" y=\"2.8\" width=\"8\" height=\"2.4\" />",
            "because the favicon is the project's grid logo");

        // Each variant uses the app's foreground for its theme, so the mark contrasts
        // the tab strip in both browser themes.
        light.Should().Contain("fill=\"#0f172a\"", "because the light variant uses the light theme's foreground");
        dark.Should().Contain("fill=\"#f8fafc\"", "because the dark variant uses the dark theme's foreground");
    }

    [Theory]
    [InlineData(ColorScheme.Light, "favicon.svg", "favicon-dark.svg")]
    [InlineData(ColorScheme.Dark, "favicon-dark.svg", "favicon.svg")]
    public async Task Requests_the_favicon_matching_the_browsers_color_scheme(
        ColorScheme colorScheme, string expectedFavicon, string otherFavicon)
    {
        await using var context = await browser.NewContextAsync(environment, colorScheme);
        var page = await context.NewPageAsync();

        // The browser picks the icon link whose media matches its color scheme, so the
        // favicon url it actually requests proves the selection (the tab icon itself is
        // drawn by the browser UI, outside the page). Before that, it probes the
        // scheme-less /favicon.ico for the tab icon and, when served a valid image, is
        // satisfied with it and never evaluates the media attributes. Failing the probe
        // forces the fallback to the media-qualified links, so the color-scheme selection
        // becomes an observable network request.
        await page.RouteAsync("**/favicon.ico", async route =>
        {
            await route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 404,
                ContentType = "text/plain",
                Body = "not found",
            });
        });

        var requested = new RequestRecorder();
        page.Request += (_, request) => requested.Record(request.Url);

        var apps = new AppsPage(page);
        await apps.LoadAsync(environment.BaseUrl);
        (await page.EvaluateAsync<bool>("() => matchMedia('(prefers-color-scheme: dark)').matches"))
            .Should()
            .Be(colorScheme == ColorScheme.Dark, "because the context emulates the given color scheme");

        await requested.WaitForAsync(
            expectedFavicon,
            TimeSpan.FromSeconds(30),
            TestContext.Current.CancellationToken);

        // Give the browser a moment to fetch further candidates, then make sure the
        // other variant was not requested.
        await Task.Delay(2000, TestContext.Current.CancellationToken);
        requested.Urls.Should().NotContain(
            otherFavicon,
            "because only the matching color scheme's favicon is used");
    }

    [Fact]
    public async Task Shows_search_box()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        await apps.SearchBox.WaitForAsync();
        (await apps.SearchBox.IsVisibleAsync()).Should().BeTrue("because the search box must be visible on load");
    }

    [Fact]
    public async Task Search_bar_is_centered_in_the_header()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.SearchBox.WaitForAsync();

        var box = await apps.SearchBox.BoundingBoxAsync()
            ?? throw new InvalidOperationException("The search box has no bounding box.");

        var viewportWidth = await apps.Page.EvaluateAsync<int>("() => window.innerWidth");
        double searchCenter = box.X + (box.Width / 2.0);
        double expectedCenter = viewportWidth / 2.0;

        searchCenter
            .Should()
            .BeApproximately(expectedCenter, 4, "because the search bar is centered in the header");
    }

    [Fact]
    public async Task Default_page_title_is_used_when_no_name_is_configured()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        (await apps.Page.TitleAsync()).Should().Be("Docker UI", "because the scenario configures no custom name");
    }

    [Fact]
    public async Task Dashboard_menu_logs_option_shows_the_dashboard_logs()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "View logs").ClickAsync();
        var dialog = apps.LogsDialog("Docker UI logs");
        await dialog.WaitForAsync();

        // The ASP.NET Core host always logs its listen address at startup, so the read must contain it.
        // A terminal only paints the rows of its viewport, so a line that old is not on the screen by
        // itself - the search is how a person reaches it, and the answer it gives is what is asserted.
        await AppsPage.WaitForLogViewTextAsync(dialog);
        await apps.LogsSearchBox.FillAsync("Now listening on");
        var shown = await AppsPage.WaitForLogViewTextAsync(dialog, "Now listening on");
        shown.Should().Contain("Now listening on", "because the logs dialog must show the real container logs");
    }

    [Fact]
    public async Task Logs_dialog_refresh_button_sits_left_of_close_and_rereads_the_logs()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "View logs").ClickAsync();
        var dialog = apps.LogsDialog("Docker UI logs");
        await dialog.WaitForAsync();

        // The line a re-read must still answer with: the newest line the view is holding. A terminal is
        // bottom-pinned, so that line is on the screen whatever else the log has grown by.
        var newestLine = AppsPage.NewestShownLine(await AppsPage.WaitForLogViewTextAsync(dialog));

        // Both buttons live in the dialog header; the refresh one is to the left of close.
        var refresh = dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Refresh", Exact = true });
        var refreshBox = await refresh.BoundingBoxAsync();
        var closeBox = await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Close", Exact = true })
            .BoundingBoxAsync();
        refreshBox.Should().NotBeNull();
        closeBox.Should().NotBeNull();
        refreshBox!.Y.Should().Be(closeBox!.Y, "because both sit in the dialog header");
        refreshBox.X.Should().BeLessThan(closeBox.X, "because the refresh button is to the left of the close button");

        // Re-reading the logs while the dialog is open succeeds and keeps showing them.
        await refresh.ClickAsync();
        await AppsPage.WaitForLogViewTextAsync(dialog, newestLine);
    }

    [Fact]
    public async Task Searching_the_logs_leaves_only_the_lines_that_contain_the_term()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // The dashboard's own logs are used here because two of their lines are known to the
        // host that writes them: ASP.NET Core logs its listen address and its content root
        // beside each other at startup, so one term selects one of them and not the other.
        var dialog = await OpenDashboardLogsAsync(apps);

        // What the view holds before the term: its newest line, which a bottom-pinned terminal always
        // shows. That is the line clearing the term has to bring back.
        var newestLine = AppsPage.NewestShownLine(await AppsPage.WaitForLogViewTextAsync(dialog));

        await apps.LogsSearchBox.FillAsync("Content root path");

        // The answer is read as text rather than as a locator on the screen: a search's answer is short,
        // so everything it kept is on screen, and the claim is about what the filter left out.
        var answer = await AppsPage.WaitForLogViewTextAsync(dialog, "Content root path");
        answer.Should().Contain("Content root path", "because the lines the term names stay");
        answer.Should().NotContain("Now listening on", "because the line beside it does not contain the term, so it is not part of the answer");

        // The count is what makes "one line" a result rather than a broken filter.
        (await apps.LogsMatchCount.First.IsVisibleAsync())
            .Should().BeTrue("because a term answers how many of the lines it kept");

        // Clearing it is not a new read: the whole read is rendered again, newest line included.
        await apps.LogsSearchBox.FillAsync(string.Empty);
        await AppsPage.WaitForLogViewTextAsync(dialog, newestLine);
    }

    [Fact]
    public async Task A_logs_search_names_the_unit_whose_lines_matched()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

        // web-stack runs an nginx and a redis service, and the api heads each unit's lines with
        // '=== <service> ===' (the test above asserts both headings are in the read). A term that belongs
        // to one unit must not leave the other unit's heading on the screen: which container an
        // answer came from is part of the answer, and a heading that stayed would say otherwise.
        var cardMenu = await apps.OpenCardMenuAsync("web-stack");
        await AppsPage.MenuItem(cardMenu, "View logs").ClickAsync();

        var dialog = apps.LogsDialog("web-stack logs");
        await AppsPage.WaitForLogViewTextAsync(dialog);

        await apps.LogsSearchBox.FillAsync("redis");

        var answer = await AppsPage.WaitForLogViewTextAsync(dialog, "=== redis ===");
        answer.Should().Contain("=== redis ===", "because an answer keeps the heading of the unit its lines came from");
        answer.Should().NotContain("=== nginx ===", "because the nginx unit's lines do not contain the term, so its section is not part of the answer");

        (await apps.LogsMatchCount.First.IsVisibleAsync())
            .Should().BeTrue("because the answer says how many lines it kept, which is what an empty section means");
    }

    [Fact]
    public async Task A_logs_term_no_line_contains_says_so_and_clearing_brings_the_read_back()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        const string term = "no-line-says-this-docker-ui-e2e";

        var dialog = await OpenDashboardLogsAsync(apps);
        var newestLine = AppsPage.NewestShownLine(await AppsPage.WaitForLogViewTextAsync(dialog));

        await apps.LogsSearchBox.FillAsync(term);

        // An empty answer says it is empty and names the term it is about, rather than showing
        // an empty panel that reads like the logs went away.
        var saysSo = await WaitForLogLinesAsync(dialog, $"No line contains \u201C{term}\u201D", HasAny, "because an empty answer says so and names the term");
        var terminal = await AppsPage.LogsTerminal(dialog).CountAsync();
        saysSo.Should().BeGreaterThan(0, "because an empty answer names the term it did not find");
        terminal.Should().Be(0, "because a read filtered to nothing shows no terminal at all, rather than an empty one");

        await apps.LogsSearchBox.FillAsync(string.Empty);
        await AppsPage.WaitForLogViewTextAsync(dialog, newestLine);
    }

    [Fact]
    public async Task A_container_that_redraws_one_line_shows_the_frame_that_survived()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("ticker-stack");

        // ticker-stack prints 20000 frames, each one 'ESC[2K' (erase the line) + 'tick-<i>' + CR, and never
        // a newline, then exits. To the log API that is one line of a few hundred kilobytes; to a terminal
        // it is one line showing the last frame. Anything else is the failure the issue measured: 198k dead
        // frames on screen, or a tab that never paints.
        var cardMenu = await apps.OpenCardMenuAsync("ticker-stack");
        await AppsPage.MenuItem(cardMenu, "View logs").ClickAsync();

        var dialog = apps.LogsDialog("ticker-stack logs");
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        var shown = await AppsPage.WaitForLogViewTextAsync(dialog, "tick-");

        var frames = TickerFrames().Matches(shown);
        frames.Should().HaveCount(1, "because every frame of a redraw run but the last one is overwritten in place, exactly as a TTY shows them");
        frames[0].Value.Should().Be("tick-19999", "because the newest frame is the one a redraw run leaves on the screen");

        // The read is byte-bounded, and the answer says so rather than reading like the whole log.
        await AppsPage.LogsTrimmedNotice(dialog)
            .WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = AppsPage.StateChangeTimeoutMs });

        // A dialog that is usable answers a search: the point of the terminal is that a huge log
        // stops freezing the page, and the field of #240 works over it unchanged.
        await apps.LogsSearchBox.FillAsync("tick-19999");
        (await apps.LogsMatchCount.First.IsVisibleAsync())
            .Should().BeTrue("because the search filters the same text a terminal is rendering");
    }

    [Fact]
    public async Task A_log_read_is_bounded_by_bytes_and_keeps_its_newest_output()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // 'tail=500' bounds lines, and a line has no size: ticker-stack's tail of 500 lines is one
        // line of ~290 KB. So the byte bound is what makes the answer small, and it has to keep the
        // newest bytes, because those are the frames a terminal would be showing.
        var read = await client.GetAppLogsAsync("Docker:ticker-stack", cancellationToken);

        var logs = read.GetProperty("logs").GetString() ?? string.Empty;

        logs.Length.Should().BeGreaterThan(0, "because a finished container's log is still its log");
        Encoding.UTF8.GetByteCount(logs)
            .Should().BeLessThanOrEqualTo(MaxLogUnitBytes, "because a log read is bounded by bytes, not only by the daemon's line count");
        logs.Should().Contain("tick-19999", "because the bytes a bound keeps are the newest ones, not the first ones of the tail");
        read.GetProperty("truncated").GetBoolean()
            .Should().BeTrue("because older output was dropped, and an answer that trims says so");
    }

    /// <summary>Opens the dashboard's own logs through the dashboard menu and returns the dialog.</summary>
    static async Task<ILocator> OpenDashboardLogsAsync(AppsPage apps)
    {
        var menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "View logs").ClickAsync();

        var dialog = apps.LogsDialog("Docker UI logs");
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        return dialog;
    }

    /// <summary>
    /// Waits until the log lines of a dialog satisfy an expectation about how many of them contain the
    /// given text, and returns that count so the caller can assert it. A count rather than a locator
    /// wait, for two reasons this feature needs both: a filtered answer may hold the same line more than
    /// once (a dashboard that restarted its own container logged its startup block twice), and a
    /// Playwright strict-mode wait refuses an ambiguous locator - which a marked-up match makes worse,
    /// since every highlighted occurrence is its own element. And "no line contains it" is a real claim
    /// here, which waiting for something to be visible cannot express.
    /// </summary>
    static async Task<int> WaitForLogLinesAsync(
        ILocator dialog,
        string text,
        Func<int, bool> expectation,
        string because)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(LogsSearchTimeoutSeconds);

        while (true)
        {
            var count = await dialog.GetByText(text).CountAsync();
            if (expectation(count))
                return count;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException(
                    $"The lines containing '{text}' never satisfied the expectation, {because}.");

            await Task.Delay(LogsSearchPollDelayMs, TestContext.Current.CancellationToken);
        }
    }


    /// <summary>
    /// The logs the api returns for the card the given key names, as one text. That read is what the
    /// dialog renders, so a test that needs to know which line is the newest one - or how many lines
    /// there are - asks the api, rather than guessing from what a terminal's viewport happens to show.
    /// </summary>
    async Task<string> GetAppLogsAsync(string key, CancellationToken cancellationToken)
    {
        using var client = new ScenarioApiClient(environment);
        var read = await client.GetAppLogsAsync(key, cancellationToken);
        return read.GetProperty("logs").GetString() ?? string.Empty;
    }

    /// <summary>
    /// A marker for the newest line of a read: the characters it begins with. A line longer than the
    /// terminal is wide is painted as several rows, so the whole line is never one string in the view's
    /// text - its beginning is.
    /// </summary>
    static string NewestReadLineMarker(string read)
    {
        var line = read
            .Split('\n')
            .Select(value => value.Trim())
            .LastOrDefault(value => value.Length > 0) ?? string.Empty;

        line.Should().NotBeEmpty("because this test needs a read with a newest line to look for");
        return line[..Math.Min(NewestLineMarkerLength, line.Length)];
    }

    /// <summary>How many lines of text a string holds: the unit a search counts and a terminal renders in.</summary>
    static int CountLines(string text) => text.Split('\n').Count(value => value.Trim().Length > 0);
    static bool HasAny(int count) => count > 0;

    /// <summary>The frames of the redrawing ticker that a log view leaves on screen.</summary>
    [GeneratedRegex(@"tick-\d+")]
    private static partial Regex TickerFrames();

    [Fact]
    public async Task Maxing_a_dialog_scrollbar_does_not_scroll_the_page_behind()
    {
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

        // The icon picker is a dialog with its own tall scrollbar.
        await apps.OpenEditDialogAsync("web-stack");
        var dialog = apps.EditAppDialog("web-stack");
        await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Choose icon", Exact = true })
            .ClickAsync();
        var picker = apps.Page.GetByRole(AriaRole.Dialog, new PageGetByRoleOptions { Name = "Choose an icon", Exact = true });
        await picker.WaitForAsync();

        var pickerBox = await picker.BoundingBoxAsync();
        pickerBox.Should().NotBeNull();

        // Max the picker's scrollbar, then wheel with the mouse inside it: the
        // dialog's scroll must not chain to the panel behind.
        var grid = picker.Locator(".grid.overflow-auto");
        await grid.EvaluateAsync("element => { element.scrollTop = element.scrollHeight; }");
        var wheelX = (float)(pickerBox!.X + (pickerBox!.Width / 2));
        var wheelY = (float)(pickerBox!.Y + (pickerBox!.Height * 0.75));
        await page.Mouse.MoveAsync(wheelX, wheelY);
        var panelScrollBefore = await panel.EvaluateAsync<long>("element => element.scrollTop");
        await page.Mouse.WheelAsync(0, 400);
        await page.Mouse.WheelAsync(0, 400);
        (await panel.EvaluateAsync<long>("element => element.scrollTop")).Should()
            .Be(panelScrollBefore, "because the dialog's scrollbar is maxed and its scroll must not chain to the page");
    }

    [Fact]
    public async Task The_apps_panel_scrollbar_hugs_the_window_edge_and_only_appears_on_overflow()
    {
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

        var panel = page.Locator("main");
        var panelBox = await panel.BoundingBoxAsync();
        panelBox.Should().NotBeNull();

        // The scroll container spans the whole window: its scrollbar sits at the
        // window's right edge, not inside the centered content column.
        panelBox.X.Should().Be(0f, "because the scroll container starts at the window's left edge");
        (panelBox.X + panelBox.Width).Should()
            .BeGreaterThan(windowWidth - 1f, "because the scroll container spans the window, so its scrollbar hugs its right edge")
            .And.BeLessThanOrEqualTo(windowWidth, "because it must not overflow the window");

        // The panel, not the page, is the scroll container: it overflows at this
        // height while the document itself never does.
        (await panel.EvaluateAsync<long>("element => element.scrollHeight - element.clientHeight")).Should()
            .BeGreaterThan(0, "because the apps overflow the short panel");
        (await page.EvaluateAsync<long>("() => document.documentElement.scrollHeight - document.documentElement.clientHeight")).Should()
            .Be(0, "because the page itself must not scroll");

        // The scrollbar only appears when the panel overflows (auto, not scroll).
        (await panel.EvaluateAsync<string>("element => getComputedStyle(element).overflowY")).Should()
            .Be("auto", "because the scrollbar must only appear when a row of apps doesn't fit");

        // The scrollbar chrome follows the dashboard theme instead of the
        // browser's always-light default: a themed thumb color and a track that
        // fades into the background.
        var scrollbarColor = await panel.EvaluateAsync<string>("element => getComputedStyle(element).scrollbarColor");
        scrollbarColor.Should().Contain("rgb(", "because the thumb color comes from the theme tokens");
        scrollbarColor.Should().Contain("rgba(0, 0, 0, 0)", "because the track fades into the page background");

        // The breathing room under the last row is a margin, which browsers leave
        // out of a scroll container's overflow: with every row fully visible, the
        // panel must not be scrollable at all (no scrollbar for padding alone).
        await page.SetViewportSizeAsync(windowWidth, 1200);
        (await panel.EvaluateAsync<long>("element => element.scrollHeight - element.clientHeight")).Should()
            .BeLessThanOrEqualTo(0, "because every row fits at this height, so the bottom margin alone must not raise a scrollbar");
    }

    [Fact]
    public async Task Context_menu_shows_the_stack_logs()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

        var menu = await apps.OpenCardMenuAsync("web-stack");
        await AppsPage.MenuItem(menu, "View logs").ClickAsync();

        var dialog = apps.LogsDialog("web-stack logs");
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // web-stack runs two units (the nginx and redis services); the read the dialog renders heads each
        // unit by its name (the compose service name). Asking for those headings by term is what puts
        // them on the screen: a terminal paints only its viewport, and the first unit's heading is above
        // it - which is exactly what a person typing in the search field is for.
        await AppsPage.WaitForLogViewTextAsync(dialog);
        await apps.LogsSearchBox.FillAsync("===");

        var answer = await AppsPage.WaitForLogViewTextAsync(dialog, "=== nginx ===");
        answer.Should().Contain("=== nginx ===", "because the nginx unit's section is named in the read");
        answer.Should().Contain("=== redis ===", "because so is the redis unit's");
    }

    [Fact]
    public async Task Single_container_app_logs_show_no_container_header()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("restart-stack", AppsPage.RunningState);

        var menu = await apps.OpenCardMenuAsync("restart-stack");
        await AppsPage.MenuItem(menu, "View logs").ClickAsync();

        var dialog = apps.LogsDialog("restart-stack logs");
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // restart-stack runs a single container and the dialog title already names the app, so its read
        // carries no per-container section header at all: the term that matches every heading the api
        // writes ('=== <unit> ===') answers with nothing.
        await apps.LogsSearchBox.FillAsync("===");
        var saysEmpty = await WaitForLogLinesAsync(
            dialog,
            "No line contains \u201C===\u201D",
            HasAny,
            "because a single-container app's read has no section header to find");
        saysEmpty.Should().BeGreaterThan(0, "because no heading line is in the read");
    }

    [Fact]
    public async Task Logs_dialog_shows_empty_state_when_no_container_logged_anything()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // partial-stack's busybox containers only sleep, so neither of them ever
        // writes a log line, even though one container is stopped.
        await apps.WaitForStateAsync("partial-stack", AppsPage.RunningState);

        var menu = await apps.OpenCardMenuAsync("partial-stack");
        await AppsPage.MenuItem(menu, "View logs").ClickAsync();

        var dialog = apps.LogsDialog("partial-stack logs");
        await dialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // With no log content the dialog shows its empty state instead of an empty log area
        // or bare (multi-container) section headers.
        var emptyState = dialog.GetByText("No logs yet.");
        await emptyState.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await emptyState.IsVisibleAsync()).Should().BeTrue("because an app whose containers logged nothing shows the empty state");
    }

    [Fact]
    public async Task View_logs_dialog_starts_scrolled_to_the_recent_logs()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

        var cancellationToken = TestContext.Current.CancellationToken;

        // Point nginx's access log at its stdout (the container log) so the requests
        // below produce log lines the dialog can display.
        await DockerCli.EnsureSucceededAsync(
            Paths.RepoRoot,
            ["exec", "web-stack-nginx-1", "sh", "-c",
                "echo 'access_log /dev/stdout;' > /etc/nginx/conf.d/e2e-logs.conf && nginx -s reload"],
            cancellationToken);

        try
        {
            // Generate enough access log lines that the dialog's log area overflows.
            // web-stack publishes 8081, so its nginx is reachable on the host's localhost.
            using var client = new HttpClient();
            var url = new Uri("http://localhost:8081/e2e-log-check");
            for (var i = 0; i < 300; i++)
            {
                // nginx may still be reloading right after the config change, so an
                // early connection can be reset; a few failures are fine because the
                // wait below polls until generated lines reach the container log.
                try
                {
                    using var response = await client.GetAsync(url, cancellationToken);
                }
                catch (HttpRequestException)
                {
                }
            }

            // Wait until a generated line is within the tail the dialog will fetch. The reload
            // leaves the old workers shutting down, whose [notice] lines interleave after the
            // access lines, so check a window rather than the single last line.
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (true)
            {
                var tail = await DockerCli.RunAsync(
                    Paths.RepoRoot,
                    ["logs", "--tail", "500", "web-stack-nginx-1"],
                    cancellationToken);

                if (tail.Succeeded &&
                    tail.StandardOutput.Contains("e2e-log-check", StringComparison.Ordinal))
                {
                    break;
                }

                if (DateTime.UtcNow >= deadline)
                    throw new TimeoutException("The generated access log lines did not reach the container log.");

                await Task.Delay(500, cancellationToken);
            }

            var menu = await apps.OpenCardMenuAsync("web-stack");
            await AppsPage.MenuItem(menu, "View logs").ClickAsync();

            var dialog = apps.LogsDialog("web-stack logs");
            await dialog.WaitForAsync();
            // A terminal, not a scroll div, renders the read now (#241), so "the dialog starts at the
            // recent logs" is a claim about which part of the read is on the screen: the newest line is
            // there, and the screen holds far fewer lines than the read has - the same overflow this test
            // used to measure with scrollHeight. The api answer is what names the newest line.
            var read = await GetAppLogsAsync("Docker:web-stack", cancellationToken);
            var newest = NewestReadLineMarker(read);
            var shown = await AppsPage.WaitForLogViewTextAsync(dialog, newest);
            CountLines(shown).Should().BeLessThan(
                CountLines(read),
                "because the generated lines are more than the screen holds, so the view cannot be showing the whole read");
            shown.Should().Contain(newest, "because the dialog opens at the most recent logs, not at the top of the read");

            // Reopening shows the cached logs immediately, so the dialog must still
            // open at the most recent lines rather than at the top of the read.
            await apps.ClickDialogBackdropAsync();
            await dialog.WaitForAsync(
                new LocatorWaitForOptions
                {
                    State = WaitForSelectorState.Hidden,
                    Timeout = AppsPage.StateChangeTimeoutMs,
                });

            var reopenedMenu = await apps.OpenCardMenuAsync("web-stack");
            await AppsPage.MenuItem(reopenedMenu, "View logs").ClickAsync();
            await dialog.WaitForAsync();

            // The cached answer is the same read, and a terminal opens at its end: that is the same
            // claim as staying pinned to the most recent lines, made about the view instead of a scroll offset.
            var shownAgain = await AppsPage.WaitForLogViewTextAsync(dialog, newest);
            shownAgain.Should().Contain(newest, "because reopening the logs from the cache opens at their newest end too");
        }
        finally
        {
            // Restore nginx's original access log target.
            await DockerCli.RunAsync(
                Paths.RepoRoot,
                ["exec", "web-stack-nginx-1", "sh", "-c",
                    "rm -f /etc/nginx/conf.d/e2e-logs.conf && nginx -s reload"],
                cancellationToken);
        }
    }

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
    public async Task Right_clicking_inside_a_dialog_opens_no_context_menu()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

        // The report is about a dialog: a right-click in a stack's logs (or the double right-click
        // of selecting a word) opened the menu of the area the dialog was opened *from*. The dialog
        // is the thing being looked at, and a menu for the page behind it answers a question nobody
        // asked - and takes the click that was meant for the dialog.
        var cardMenu = await apps.OpenCardMenuAsync("web-stack");
        await AppsPage.MenuItem(cardMenu, "View logs").ClickAsync();

        var logs = apps.LogsDialog("web-stack logs");
        await logs.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        await logs.ClickAsync(new LocatorClickOptions { Button = MouseButton.Right });
        await AssertNoContextMenuOpensAsync(apps, "web-stack", "a single right-click in the logs panel");

        await logs.ClickAsync(new LocatorClickOptions { Button = MouseButton.Right, ClickCount = 2 });
        await AssertNoContextMenuOpensAsync(apps, "web-stack", "a double right-click in the logs panel");
    }

    [Fact]
    public async Task Right_clicking_the_apps_area_still_opens_the_dashboard_menu()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // The other side of the same rule: the apps area is the dashboard menu's trigger zone, and
        // nothing about a dialog's edge should cost a right-click on an empty part of that zone.
        var menu = await apps.OpenDashboardMenuAsync();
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
    public async Task Hiding_an_app_moves_it_to_the_hidden_apps_dialog()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // Hiding from the app's own menu removes its card from the dashboard.
        await apps.HideAppAsync("web-stack");
        (await apps.Card("web-stack").CountAsync()).Should().Be(0, "because the app was hidden");

        // The dashboard menu's "View hidden apps" then lists it.
        var dialog = await apps.OpenHiddenAppsDialogAsync();
        await dialog.WaitForAsync();
        await dialog
            .GetByText("web-stack", new LocatorGetByTextOptions { Exact = true })
            .WaitForAsync();

        // Showing it from the dialog brings the card back to the dashboard.
        await AppsPage.ShowHiddenAppAsync(dialog, "web-stack");
        await apps.WaitForAppAsync("web-stack");

        // Showing it again drops the 'Hidden' override entirely: false is the default,
        // so the settings file stays free of redundant entries. Poll because the
        // container's write is only visible to the host once file sharing catches up.
        var cancellationToken = TestContext.Current.CancellationToken;
        var deadline = DateTime.UtcNow.AddSeconds(15);

        while (true)
        {
            using var document = JsonDocument.Parse(
                await environment.ReadSettingsAsync(cancellationToken));
            var hasHiddenOverride = document.RootElement
                .TryGetProperty("DockerUI", out var dockerUi) &&
                dockerUi.TryGetProperty("Apps", out var appsSection) &&
                ScenarioSettingsJson.FindEntry(appsSection, "Key", "Docker:web-stack")
                    ?.TryGetProperty("Hidden", out _) == true;

            if (!hasHiddenOverride)
                break;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException(
                    "The 'Hidden' override was not removed from appsettings after showing the app.");

            await Task.Delay(200, cancellationToken);
        }
    }

    [Fact]
    public async Task Hiding_a_shortcut_moves_it_to_the_hidden_apps_dialog()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        const string name = "E2E Eta";
        await apps.CreateShortcutAsync(name, "https://example.com/eta");
        await apps.WaitForAppAsync(name);

        // Hiding from the shortcut's own menu removes its card from the dashboard.
        await apps.HideAppAsync(name);
        (await apps.Card(name).CountAsync()).Should().Be(0, "because the shortcut was hidden");

        // Hiding is the same kind of choice whatever made the card, so it is stored as a per-card
        // setting under the shortcut's card key - not on the shortcut record, which keeps only the
        // link a person typed.
        using (var document = JsonDocument.Parse(
                   await environment.ReadSettingsAsync(TestContext.Current.CancellationToken)))
        {
            var stored = document.RootElement
                .GetProperty("DockerUI")
                .GetProperty("Apps")
                .EnumerateArray()
                .SingleOrDefault(element =>
                    element.TryGetProperty("Key", out var cardKey) &&
                    string.Equals(cardKey.GetString(), $"Shortcut:{name}", StringComparison.Ordinal));

            stored.ValueKind.Should().Be(JsonValueKind.Object, "because the hidden card is a setting in appsettings");
            stored.GetProperty("Hidden").GetBoolean().Should().BeTrue();
        }

        // The dashboard menu's "View hidden apps" then lists it.
        var dialog = await apps.OpenHiddenAppsDialogAsync();
        await dialog.WaitForAsync();
        await dialog
            .GetByText(name, new LocatorGetByTextOptions { Exact = true })
            .WaitForAsync();

        // Showing it from the dialog brings the card back to the dashboard.
        await AppsPage.ShowHiddenAppAsync(dialog, name);

        // Close the dialog so the card menu is clickable again.
        await apps.ClickDialogBackdropAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        await apps.WaitForAppAsync(name);
        await apps.DeleteShortcutAsync(name);
    }

    [Fact]
    public async Task App_card_name_has_no_redundant_title_tooltip()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // The name is already visible on the card, so the heading needs no native title tooltip.
        var headingTitle = await apps.Page
            .GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "web-stack", Exact = true })
            .GetAttributeAsync("title");

        headingTitle.Should().BeNull("because the app name is shown on the card");
    }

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

    [Fact]
    public async Task Theme_selection_applies_and_persists_across_reload()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var menu = await apps.OpenDashboardMenuAsync();
        var themeMenu = await apps.OpenGroupSubmenuAsync(menu, "Theme");
        await AppsPage.MenuItem(themeMenu, "Dark blue").ClickAsync();
        (await apps.Page.Locator("html[data-theme='dark-blue']").CountAsync()).Should().Be(1);

        await apps.Page.ReloadAsync();
        await apps.WaitForAppAsync("web-stack");
        (await apps.Page.Locator("html[data-theme='dark-blue']").CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task System_theme_resolves_against_the_emulated_color_scheme()
    {
        // With a dark OS scheme, 'system' resolves to the dark theme and the
        // preference persists across reloads.
        await using var darkContext = await browser.NewContextAsync(environment, ColorScheme.Dark);
        var darkApps = new AppsPage(await darkContext.NewPageAsync());
        await darkApps.LoadAsync(environment.BaseUrl);
        await darkApps.WaitForAppAsync("web-stack");

        var menu = await darkApps.OpenDashboardMenuAsync();
        var themeMenu = await darkApps.OpenGroupSubmenuAsync(menu, "Theme");
        await AppsPage.MenuItem(themeMenu, "System").ClickAsync();
        (await darkApps.Page.Locator("html[data-theme='dark']").CountAsync()).Should().Be(1);

        await darkApps.Page.ReloadAsync();
        await darkApps.WaitForAppAsync("web-stack");
        (await darkApps.Page.Locator("html[data-theme='dark']").CountAsync()).Should().Be(1);

        // With a light OS scheme, the same 'system' preference resolves to light.
        await using var lightContext = await browser.NewContextAsync(environment, ColorScheme.Light);
        var lightApps = new AppsPage(await lightContext.NewPageAsync());
        await lightApps.LoadAsync(environment.BaseUrl);
        await lightApps.WaitForAppAsync("web-stack");

        var lightMenu = await lightApps.OpenDashboardMenuAsync();
        var lightThemeMenu = await lightApps.OpenGroupSubmenuAsync(lightMenu, "Theme");
        await AppsPage.MenuItem(lightThemeMenu, "System").ClickAsync();
        (await lightApps.Page.Locator("html[data-theme='light']").CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Docker_theme_applies_the_gradient_header()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var menu = await apps.OpenDashboardMenuAsync();
        var themeMenu = await apps.OpenGroupSubmenuAsync(menu, "Theme");
        await AppsPage.MenuItem(themeMenu, "Docker").ClickAsync();

        (await apps.Page.Locator("html[data-theme='docker']").CountAsync()).Should().Be(1);
        (await apps.Page
               .Locator("header")
               .EvaluateAsync<string>("(el) => getComputedStyle(el).backgroundImage"))
            .Should()
            .Contain(
                "linear-gradient",
                "because the Docker theme matches the Docker Desktop gradient bar");
    }

    [Fact]
    public async Task Docker_theme_search_field_uses_the_docker_blue()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var backgroundColor = await apps.Page.EvaluateAsync<string>(
            "() => { for (const sheet of document.styleSheets) { let rules; try { rules = sheet.cssRules; } catch (e) { continue; } for (const rule of rules) { if (rule.selectorText && rule.selectorText.includes('docker') && rule.selectorText.includes('search')) return rule.style.backgroundColor; } } return ''; }");

        backgroundColor
            .Should()
            .Be("rgb(28, 58, 130)", "because the Docker search field matches the Docker Desktop blue");
    }

    [Fact]
    public async Task Shows_running_apps_with_running_state()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);
        await apps.WaitForStateAsync("restart-stack", AppsPage.RunningState);
        await apps.WaitForStateAsync("e2e-standalone", AppsPage.RunningState);

        var allRunning = await Task.WhenAll(
            apps.CardInState("web-stack", AppsPage.RunningState).IsVisibleAsync(),
            apps.CardInState("solo-stack", AppsPage.RunningState).IsVisibleAsync(),
            apps.CardInState("restart-stack", AppsPage.RunningState).IsVisibleAsync(),
            apps.CardInState("e2e-standalone", AppsPage.RunningState).IsVisibleAsync());
        allRunning.Should().NotContain(false, "because every started stack's card must carry the running state");
    }

    [Fact]
    public async Task Shows_stopped_apps_with_stopped_state()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        await apps.WaitForStateAsync("stopped-stack", AppsPage.StoppedState);
        await apps.WaitForStateAsync("start-stack", AppsPage.StoppedState);

        var allStopped = await Task.WhenAll(
            apps.CardInState("stopped-stack", AppsPage.StoppedState).IsVisibleAsync(),
            apps.CardInState("start-stack", AppsPage.StoppedState).IsVisibleAsync());
        allStopped.Should().NotContain(false, "because stacks with no running containers must carry the stopped state");
    }

    [Fact]
    public async Task Stack_with_a_stopped_container_shows_as_running()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // partial-stack keeps one of its two containers stopped; the stack still counts as running.
        await apps.WaitForStateAsync("partial-stack", AppsPage.RunningState);
        (await apps.CardInState("partial-stack", AppsPage.RunningState).IsVisibleAsync())
            .Should().BeTrue("because a stack with a running container is shown as running");
    }

    [Fact]
    public async Task Stack_with_failing_containers_shows_a_problem_badge_per_service()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // crash-stack has one crashed, one crash-looping and one unhealthy service; the badge
        // names every failing service, in service-name order.
        await apps.WaitForProblemBadgeAsync(
            "crash-stack",
            "crashed: Crashed (exit code 7); looping: Crash-looping (last exit code 5); sick: Unhealthy (health check failing)");

        // The app counts as running (a container is up), but its icon darkens like a stopped one.
        var icon = apps.CardIcon("crash-stack");
        var filter = await icon.EvaluateAsync<string>("(el) => getComputedStyle(el).filter");
        filter.Should().Contain("brightness", "because an app with a problem shows a darkened icon");
    }

    [Fact]
    public async Task Container_with_failed_start_shows_a_problem_badge()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // A failed 'docker run' leaves the container 'created' with the failure exit code.
        await apps.WaitForProblemBadgeAsync("e2e-failed-start", "Failed to start (exit code 127)");

        var icon = apps.CardIcon("e2e-failed-start");
        var filter = await icon.EvaluateAsync<string>("(el) => getComputedStyle(el).filter");
        filter.Should().Contain("brightness", "because a failed start leaves a darkened icon");
    }

    [Fact]
    public async Task Never_started_and_paused_containers_are_darkened_without_a_problem()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // A container that was created but never started, and a paused container, are stopped
        // on purpose: darkened like stopped apps, but without a problem badge.
        await apps.WaitForAppAsync("e2e-never-started");
        await apps.WaitForAppAsync("e2e-paused");

        (await apps.CardProblemBadge("e2e-never-started").CountAsync())
            .Should().Be(0, "because a never-started container has no exit code yet");
        (await apps.CardProblemBadge("e2e-paused").CountAsync())
            .Should().Be(0, "because a paused container is stopped on purpose");

        foreach (var name in new[] { "e2e-never-started", "e2e-paused" })
        {
            var filter = await apps.CardIcon(name).EvaluateAsync<string>("(el) => getComputedStyle(el).filter");
            filter.Should().Contain("brightness", "because a stopped app shows a darkened icon");
        }
    }

    [Fact]
    public async Task Healthy_apps_show_no_problem_badge()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // Running apps without a problem show no badge.
        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);
        await apps.WaitForStateAsync("e2e-standalone", AppsPage.RunningState);

        (await apps.CardProblemBadge("web-stack").CountAsync())
            .Should().Be(0, "because a healthy running app has no problem");
        (await apps.CardProblemBadge("e2e-standalone").CountAsync())
            .Should().Be(0, "because a healthy running app has no problem");
    }

    [Fact]
    public async Task Search_filters_cards_by_name()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        await apps.SearchBox.FillAsync("web");
        (await apps.Card("web-stack").CountAsync()).Should().Be(1);
        (await apps.Card("solo-stack").CountAsync()).Should().Be(0);

        await apps.SearchBox.FillAsync("zz-no-match");
        await apps.NoMatchesMessage("zz-no-match").WaitForAsync();

        await apps.SearchBox.FillAsync(string.Empty);
        await apps.WaitForAppAsync("solo-stack");
    }

    [Fact]
    public async Task Production_page_emits_no_signalr_traces_to_the_console()
    {
        await using var context = await browser.NewContextAsync(environment);
        var page = await context.NewPageAsync();
        var apps = new AppsPage(page);
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // The SignalR handshake happens on page load; give it time to fully complete.
        await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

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

        await apps.DragCardAsync(first, second);

        // The dragged card takes the hovered card's slot; the rest keep their relative order.
        var expected = new List<string> { second, first };
        expected.AddRange(names.Skip(2));
        await apps.WaitForCardOrderAsync(expected);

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
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var names = await apps.CardNamesAsync();
        names.Count.Should().BeGreaterThan(1, "because the scenario runs several demo stacks");

        // Playwright's DragToAsync runs the whole gesture at once, so the mid-drag
        // indicator is exercised with raw drag events that keep the drag in flight.
        await apps.BeginCardDragAsync(names[0]);

        await apps.DropIndicator.WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

        await apps.EndCardDragAsync(names[0]);

        await apps.DropIndicator.WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Hidden });
    }

    [Fact]
    public async Task Context_menu_of_running_app_disables_start()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

        var menu = await apps.OpenCardMenuAsync("web-stack");
        (await AppsPage.MenuItem(menu, "Start").IsDisabledAsync()).Should().BeTrue();
        (await AppsPage.MenuItem(menu, "Stop").IsDisabledAsync()).Should().BeFalse();
        (await AppsPage.MenuItem(menu, "Restart").IsDisabledAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task Context_menu_of_stopped_app_disables_stop_and_restart()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("stopped-stack", AppsPage.StoppedState);

        var menu = await apps.OpenCardMenuAsync("stopped-stack");
        (await AppsPage.MenuItem(menu, "Start").IsDisabledAsync()).Should().BeFalse();
        (await AppsPage.MenuItem(menu, "Stop").IsDisabledAsync()).Should().BeTrue();
        (await AppsPage.MenuItem(menu, "Restart").IsDisabledAsync()).Should().BeTrue("because restarting a stopped app would only start it");
    }

    [Fact]
    public async Task Stop_then_start_transitions_state()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);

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

        menu = await apps.OpenCardMenuAsync("solo-stack");
        (await AppsPage.MenuItem(menu, "Start").IsDisabledAsync()).Should().BeFalse();
        (await AppsPage.MenuItem(menu, "Stop").IsDisabledAsync()).Should().BeTrue();
        await AppsPage.MenuItem(menu, "Start").ClickAsync();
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

        var menu = await apps.OpenCardMenuAsync("solo-stack");
        await AppsPage.MenuItem(menu, "Stop").ClickAsync();

        // The push, not the response: the card shows the app stopped while the page's call is still open.
        await apps.WaitForStateAsync("solo-stack", AppsPage.StoppedState);

        (await apps.CardProgressBar("solo-stack").CountAsync())
            .Should().BeGreaterThan(0, "because the page's own stop request is still open");

        var busyMenu = await apps.OpenCardMenuAsync("solo-stack");
        (await AppsPage.MenuItem(busyMenu, "Start").IsDisabledAsync())
            .Should().BeTrue("because a second verb would act on containers this one is still acting on");
        await apps.CloseMenuAsync(busyMenu);

        // A window, not a state: once the call settles the same menu answers normally.
        await apps.WaitForCardIdleAsync("solo-stack");
        menu = await apps.OpenCardMenuAsync("solo-stack");
        (await AppsPage.MenuItem(menu, "Start").IsDisabledAsync())
            .Should().BeFalse("because the card is idle again once the request has settled");
        await AppsPage.MenuItem(menu, "Start").ClickAsync();
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);
    }


    [Fact]
    public async Task Restart_restarts_the_app_containers()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("restart-stack", AppsPage.RunningState);

        var cancellationToken = TestContext.Current.CancellationToken;
        var startedAtBefore = await ContainerStartedAtAsync("restart-stack-web-1", cancellationToken);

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

        startedAtAfter.Should().NotBe(startedAtBefore, "because the restart action restarts the app's containers");
        await apps.WaitForStateAsync("restart-stack", AppsPage.RunningState);
    }

    [Fact]
    public async Task Starting_stopped_app_transitions_to_running()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("start-stack", AppsPage.StoppedState);

        var menu = await apps.OpenCardMenuAsync("start-stack");
        (await AppsPage.MenuItem(menu, "Start").IsDisabledAsync()).Should().BeFalse();
        await AppsPage.MenuItem(menu, "Start").ClickAsync();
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
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);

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
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("start-stack", AppsPage.StoppedState);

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

        opacity.Should().Be("1", "because hovering a stopped app's card reveals its play overlay");

        await overlay.ClickAsync();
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
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);

        // web-stack publishes 8081, so its card url is http://localhost:8081.
        var openedPage = await apps.Page.RunAndWaitForPopupAsync(() => apps.Card("web-stack").ClickAsync());

        await openedPage.WaitForLoadStateAsync();
        openedPage.Url.Should().StartWith("http://localhost:8081");
        await openedPage.GetByText("Welcome to nginx!").WaitForAsync();
        await openedPage.CloseAsync();
    }

    [Fact]
    public async Task Middle_clicking_card_with_url_opens_new_tab()
    {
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

        // web-stack publishes 8081, so its card url is http://localhost:8081.
        var openedPage = await apps.Page.RunAndWaitForPopupAsync(
            () => apps.Card("web-stack").ClickAsync(new LocatorClickOptions { Button = MouseButton.Middle }));

        await openedPage.WaitForLoadStateAsync();
        openedPage.Url.Should().StartWith("http://localhost:8081", "because the app opens in a new tab");
        await openedPage.GetByText("Welcome to nginx!").WaitForAsync();
        await openedPage.CloseAsync();

        (await apps.Page.EvaluateAsync<bool>("() => window.middlePrevented"))
            .Should().BeTrue("because the wheel click suppresses the browser's autoscroll");
    }

    [Fact]
    public async Task Clicking_card_without_url_opens_nothing()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("e2e-standalone", AppsPage.RunningState);

        await apps.Card("e2e-standalone").ClickAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(1500), TestContext.Current.CancellationToken);

        context.Pages.Count.Should().Be(1, "because the app has no url to open");
    }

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
    public async Task Hidden_apps_dialog_keeps_its_size_when_an_app_is_reshown()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);

        // Hide an app so the dialog has a card that can disappear.
        await apps.HideAppAsync("solo-stack");

        var dialog = await apps.OpenHiddenAppsDialogAsync();
        var showButton = dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Show solo-stack", Exact = true });
        await showButton.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // Reshowing the app empties the list, but the dialog must keep the size it opened with.
        var heightBefore = await DialogHeightAsync(dialog);
        await AppsPage.ShowHiddenAppAsync(dialog, "solo-stack");
        await showButton.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        (await DialogHeightAsync(dialog)).Should()
            .Be(heightBefore, "because the hidden apps dialog keeps the size it opened with");

        await dialog
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Close", Exact = true })
            .ClickAsync();
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
    }

    [Fact]
    public async Task Reshowing_a_hidden_app_does_not_flash_the_cards()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);

        await apps.HideAppAsync("solo-stack");

        var dialog = await apps.OpenHiddenAppsDialogAsync();
        var showButton = dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Show solo-stack", Exact = true });
        await showButton.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // Stretch the visibility round-trip so the in-flight window is wide enough to
        // observe: while it is pending, the card must stay at full opacity instead of
        // dimming and snapping back (the reported "flash" when reshowing).
        var cancellationToken = TestContext.Current.CancellationToken;
        await apps.Page.RouteAsync("**/apps/visibility**", async route =>
        {
            await Task.Delay(1_000, cancellationToken);
            await route.ContinueAsync();
        });

        await showButton.ClickAsync();

        // Sample the card's computed opacity while it is still on screen.
        var opacities = new List<string>();
        var deadline = DateTime.UtcNow.AddMilliseconds(AppsPage.StateChangeTimeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            var opacity = await apps.Page.EvaluateAsync<string?>(
                """
                () => {
                    const button = document.querySelector('button[aria-label="Show solo-stack"]');
                    return button === null ? null : getComputedStyle(button).opacity;
                }
                """);

            if (opacity is null)
                break;

            opacities.Add(opacity);
            await Task.Delay(16, cancellationToken);
        }

        await showButton.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        opacities.Should().NotBeEmpty(
            "because the card stays on screen while the show request is in flight");
        opacities.Should().OnlyContain(
            opacity => opacity == "1",
            "because reshowing a hidden app must not dim the cards while the request is in flight");
    }

    /// <summary>
    /// A refresh keeps the top bar. The session check used to stand between the old page and the whole
    /// dashboard: while it was open the page rendered nothing, so a refresh took the search bar away for
    /// the length of that round-trip and then put everything back at once - the reported blink. What the
    /// check decides is who owns the panel below the bar, the app list or the login page; it does not
    /// decide whether the bar exists.
    /// </summary>
    /// <remarks>
    /// The window is one local round-trip on a healthy machine, so it is produced rather than hoped for:
    /// the check is answered three seconds after the page asked for it. That is also what makes this test
    /// fail for the right reason on a build that gates the shell - the samples below go false for as long
    /// as that build renders nothing.
    /// </remarks>
    [Fact]
    public async Task Reloading_the_page_keeps_the_top_bar_while_the_session_is_being_checked()
    {
        // How long the session check stays open. The assertions run inside it; the product asks nothing
        // of anyone, this is only the time the test needs to read the page.
        const int SessionCheckDelayMs = 3_000;

        // How often the page is asked whether it has a top bar. A three second window is wide enough
        // that this cannot miss it; the document swap is the one gap the test does not count against
        // the page.
        const int SampleIntervalMs = 50;

        var cancellationToken = TestContext.Current.CancellationToken;
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        var sessionCheckAnswered = false;
        await apps.Page.RouteAsync("**/api/auth/me**", async route =>
        {
            await Task.Delay(SessionCheckDelayMs, cancellationToken);
            await route.ContinueAsync();
            sessionCheckAnswered = true;
        });

        await apps.ReloadCommitAsync();

        // Sampled, not waited for: a page that renders nothing until the check answers would satisfy a
        // wait a few seconds later and still have blinked.
        var sampleStartedAt = DateTime.UtcNow;
        var sightings = new List<(int AtMs, bool Seen)>();
        var deadline = sampleStartedAt.AddMilliseconds(SessionCheckDelayMs + AppsPage.StateChangeTimeoutMs);
        while (!sessionCheckAnswered && DateTime.UtcNow < deadline)
        {
            var at = (int)(DateTime.UtcNow - sampleStartedAt).TotalMilliseconds;
            sightings.Add((at, await apps.SearchBox.CountAsync() > 0));
            await Task.Delay(SampleIntervalMs, cancellationToken);
        }

        sessionCheckAnswered.Should().BeTrue("because the session check really was held open");
        sightings.Should().NotBeEmpty("because the page was read while the check was open");

        // The document swap itself is a moment with no top bar on it, so the claim is the two things
        // a person can see: how long the bar takes to come back, and that it does not go away again.
        var firstSeenIndex = sightings.FindIndex(sighting => sighting.Seen);
        firstSeenIndex.Should().BeGreaterThanOrEqualTo(0, "because the top bar comes back after a refresh");
        sightings[firstSeenIndex].AtMs
            .Should().BeLessThan(SessionCheckDelayMs / 4,
                "because the top bar does not wait for the session check - a build that gates the page " +
                "on that request can only show the bar once the check answers");
        sightings.Skip(firstSeenIndex).Should().OnlyContain(
            sighting => sighting.Seen,
            "because the top bar does not disappear again once the page has it");

        // The check's answer is still what owns the panel: the cards arrive when it does.
        await apps.WaitForAppAsync("web-stack");
        (await apps.SearchBox.CountAsync())
            .Should().BeGreaterThan(0, "because the page that finishes loading keeps the top bar it showed");
    }

    /// <summary>
    /// The other half of that window: while the session is still being checked, a failed apps request says
    /// nothing about the Docker daemon - what is unknown is the sign-in - so the panel keeps its loading
    /// state instead of claiming the daemon is unreachable. And that holding is not a permanent state: once
    /// the session has answered, the panel answers too.
    /// </summary>
    [Fact]
    public async Task While_the_session_is_being_checked_the_panel_does_not_blame_the_daemon()
    {
        // Long enough to read the page inside: the check is one local round-trip, and nothing in the
        // product is asked to be slow.
        const int SessionCheckDelayMs = 2_000;

        // How often the panel is asked whether it has answered yet.
        const int SampleIntervalMs = 100;

        var cancellationToken = TestContext.Current.CancellationToken;
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());

        await apps.Page.RouteAsync("**/api/auth/me**", async route =>
        {
            await Task.Delay(SessionCheckDelayMs, cancellationToken);
            await route.ContinueAsync();
        });

        // An apps answer that is an error and not a 401: a refused session would end the check itself,
        // and this case is the one where the sign-in is simply not known yet.
        await apps.Page.RouteAsync("**/api/apps", async route =>
            await route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 503,
                Body = """{"detail":"the daemon is not reachable"}""",
                Headers = new Dictionary<string, string> { ["content-type"] = "application/problem+json" },
            }));

        await apps.LoadAsync(environment.BaseUrl);
        await apps.SearchBox.WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = AppsPage.StateChangeTimeoutMs });

        (await apps.LoadError.CountAsync())
            .Should().Be(0,
                "because the apps request failed while the session was unknown, and that is not an answer about the daemon");

        // The other half of the guard: it must not become a permanent loading state. Once the session has
        // answered, the panel answers too - and either answer is honest. The failed read is one of them; the
        // other is a list the hub pushed while we were asking, which is a real read of a live daemon (the
        // monitor broadcasts on change, and on a machine running several scenarios things do change). What
        // this refuses is a panel that is still spinning after the thing it waited for has arrived.
        var sampleStartedAt = DateTime.UtcNow;
        var answered = false;
        var deadline = sampleStartedAt.AddMilliseconds(AppsPage.StateChangeTimeoutMs);
        while (!answered && DateTime.UtcNow < deadline)
        {
            answered = await apps.LoadError.CountAsync() > 0 || (await apps.CardNamesAsync()).Count > 0;
            if (!answered)
                await Task.Delay(SampleIntervalMs, cancellationToken);
        }

        answered.Should().BeTrue(
            "because the panel does not keep its loading state once the session it was waiting for has answered");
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

    [Fact]
    public async Task Stopped_app_icon_is_darkened_with_a_stop_glyph_that_becomes_play_on_hover()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("adguard", AppsPage.RunningState);

        var icon = apps.CardIconImage("adguard");
        var menu = await apps.OpenCardMenuAsync("adguard");
        await AppsPage.MenuItem(menu, "Stop").ClickAsync();

        // The progress bar is only rendered while the stop call is in flight, and the icon
        // darkens as soon as the stop is initiated — before the daemon reports the state.
        var barSeen = false;
        var iconDarkened = false;
        var deadline = DateTime.UtcNow.AddSeconds(AppsPage.StateChangeTimeoutMs / 1000);
        while (DateTime.UtcNow < deadline && (!barSeen || !iconDarkened))
        {
            if (!barSeen && (await apps.CardProgressBar("adguard").CountAsync()) > 0)
                barSeen = true;

            if (!iconDarkened)
            {
                var filter = await icon.EvaluateAsync<string>("(el) => getComputedStyle(el).filter");
                iconDarkened = filter.Contains("brightness", StringComparison.Ordinal);
            }

            if (!barSeen || !iconDarkened)
                await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        barSeen.Should().BeTrue("because the app icon shows a progress bar while the app stops");
        iconDarkened.Should().BeTrue("because a stopping app's icon darkens immediately");

        await apps.WaitForStateAsync("adguard", AppsPage.StoppedState);

        // A stop glyph sits on the darkened icon while the card is not hovered. The pointer
        // is still over the card from opening its context menu, so move it away first.
        var overlay = apps.CardPlayOverlay("adguard");
        var stopGlyph = overlay.Locator("span").Nth(0);
        var playGlyph = overlay.Locator("span").Nth(1);
        await stopGlyph.WaitForAsync(new LocatorWaitForOptions { Timeout = 10_000 });

        await apps.Page.Mouse.MoveAsync(0, 0);
        var stopOpacity = string.Empty;
        deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            stopOpacity = await stopGlyph.EvaluateAsync<string>("(el) => getComputedStyle(el).opacity");
            if (stopOpacity == "1")
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        stopOpacity.Should().Be("1", "because a stopped app shows its stop glyph while idle");

        // Hovering swaps the stop glyph for a play glyph.
        await apps.Card("adguard").HoverAsync();
        var playOpacity = string.Empty;
        deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            playOpacity = await playGlyph.EvaluateAsync<string>("(el) => getComputedStyle(el).opacity");
            if (playOpacity == "1")
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        playOpacity.Should().Be("1", "because hovering a stopped app's card reveals its play glyph");
        (await stopGlyph.EvaluateAsync<string>("(el) => getComputedStyle(el).opacity"))
            .Should().Be("0", "because the stop glyph is hidden while the play glyph is shown");

        await overlay.ClickAsync();
        await apps.WaitForStateAsync("adguard", AppsPage.RunningState);
        context.Pages.Count.Should().Be(1, "because the app has no url to open");
    }

    [Fact]
    public async Task Progress_bar_is_red_while_stopping_and_green_while_starting()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);

        var menu = await apps.OpenCardMenuAsync("solo-stack");
        await AppsPage.MenuItem(menu, "Stop").ClickAsync();
        var stopColor = await CaptureProgressColorAsync(apps, "solo-stack", AppsPage.StoppedState);
        stopColor.Should().Be("rgb(239, 68, 68)", "because the progress bar is red while the app stops");
        await apps.WaitForStateAsync("solo-stack", AppsPage.StoppedState);

        menu = await apps.OpenCardMenuAsync("solo-stack");
        await AppsPage.MenuItem(menu, "Start").ClickAsync();
        var startColor = await CaptureProgressColorAsync(apps, "solo-stack", AppsPage.RunningState);
        startColor.Should().Be("rgb(34, 197, 94)", "because the progress bar is green while the app starts");
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);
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

    /// <summary>Fetches the given favicon from the dashboard and returns its SVG content.</summary>
    static async Task<string> FetchFaviconAsync(HttpClient client, Uri baseUrl, string path, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(new Uri(baseUrl, path), cancellationToken);
        response.IsSuccessStatusCode.Should().BeTrue("because the favicon is served by the dashboard");

        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        content.Should().StartWith("<svg", "because the favicon is an SVG, not a raster image");
        return content;
    }

    static async Task<string> ContainerStartedAtAsync(string containerName, CancellationToken cancellationToken)
    {
        var result = await DockerCli.EnsureSucceededAsync(
            Paths.RepoRoot,
            ["inspect", "-f", "{{.State.StartedAt}}", containerName],
            cancellationToken);
        return result.StandardOutput.Trim();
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

    /// <summary>The dialog panel's current height in pixels.</summary>
    static async Task<double> DialogHeightAsync(ILocator dialog)
    {
        var box = await dialog.BoundingBoxAsync()
            ?? throw new InvalidOperationException("The dialog has no bounding box.");
        return box.Height;
    }

    /// <summary>
    /// The apps the dashboard currently lists, straight from the API: each card's key (what
    /// the order endpoint and the settings file use) next to the display name the grid shows
    /// and the source it came from, so an assertion about persisted identities stays correct
    /// when a card's title differs from what its runtime calls it.
    /// </summary>
    static async Task<IReadOnlyList<(string Key, string DisplayName, string Source)>> GetApiAppsAsync(
        ScenarioApiClient client, CancellationToken cancellationToken)
    {
        var appList = await client.GetAppsAsync(cancellationToken);
        return appList.EnumerateArray()
            .Select(element => (
                element.GetProperty("key").GetString() ?? string.Empty,
                element.GetProperty("displayName").GetString() ?? string.Empty,
                element.GetProperty("source").GetString() ?? string.Empty))
            .ToList();
    }

    /// <summary>Deletes a shortcut through the API (the same endpoint the card's menu uses).</summary>
    static async Task DeleteShortcutViaApiAsync(ScenarioApiClient client, string name, CancellationToken cancellationToken)
    {
        using var response = await client.DeleteShortcutAsync(name, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}

/// <summary>
/// Records the urls the page requests and lets callers wait until a specific one is made.
/// Attach to the page's <c>Request</c> event before navigating so no request is missed.
/// </summary>
sealed class RequestRecorder
{
    readonly Lock gate = new();

    readonly List<string> urls = [];

    public IReadOnlyList<string> Urls
    {
        get
        {
            lock (gate)
                return [.. urls];
        }
    }

    public void Record(string url)
    {
        lock (gate)
            urls.Add(url);
    }

    /// <summary>Waits until a request to the given path is recorded, or the timeout elapses.</summary>
    public async Task WaitForAsync(string path, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (true)
        {
            if (Contains(path))
                return;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"No request to '{path}' was made. Requested urls: {string.Join(", ", Urls)}");

            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(100, cancellationToken);
        }
    }

    bool Contains(string path)
    {
        lock (gate)
            return urls.Any(url => url.Contains(path, StringComparison.Ordinal));
    }
}
