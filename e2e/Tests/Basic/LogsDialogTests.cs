using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// The logs dialog: one read of a stack's logs, which container each line came from, and what a read
/// bounded by bytes does when a container only ever redraws one line. A line has no size, so the bound is
/// bytes and the terminal is what collapses a redraw run to the frame that survives it; the ticker stack
/// makes that measurable (20 000 carriage returns, no newline). Searching those logs is a view in the
/// browser over the read that was already made, so the term never reaches the API.
///
/// <para>
/// The class is partial because the ticker frames are counted with a source-generated regular expression,
/// which needs a partial method.
/// </para>
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed partial class LogsDialogTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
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

    /// <summary>How long to let a log search apply before claiming its answer is wrong.</summary>
    const int LogsSearchTimeoutSeconds = 15;

    /// <summary>How often to recount the log lines while waiting for a search's answer.</summary>
    const int LogsSearchPollDelayMs = 100;

    /// <summary>The byte bound one unit's log output may reach (the api's <c>LogTail.MaxUnitBytes</c>; the image is what is tested here, so the number is spelled out).</summary>
    const int MaxLogUnitBytes = 256 * 1024;

    /// <summary>How many leading characters of a read's newest line identify it in a terminal: fewer than a row of one, so the marker survives the wrapping of a long line.</summary>
    const int NewestLineMarkerLength = 40;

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
}
