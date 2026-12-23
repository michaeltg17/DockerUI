using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// What a card shows about the state the runtime reported: running, stopped, a stack whose one failing
/// service is badged per service rather than as a bad stack, a container that never started (darkened, not
/// a problem). A stopped card's icon carries a stop glyph that becomes play on hover, because the action
/// and the state are the same answer.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class CardStateTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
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
}
