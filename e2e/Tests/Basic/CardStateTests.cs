using System.Text.Json;
using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// What a card shows about the state the runtime reported: running, stopped, the in-between state a
/// health check inside its start period holds a service in (the runtime's own, not one a client caused),
/// a stack whose one failing service is badged per service rather than as a bad stack, a container that
/// never started (darkened, not a problem). A stopped card's icon carries a stop glyph that becomes play
/// on hover, because the action and the state are the same answer.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class CardStateTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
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

    /// <summary>
    /// The stack whose one service the runtime keeps in its health-check start period (see
    /// <c>e2e/scenarios/basic/stacks/warm-stack</c>): the fixture for the state the runtime marks by
    /// itself, so it is asked about by its card key, like every other card.
    /// </summary>
    const string WarmStackKey = "Docker:warm-stack";

    [Fact]
    public async Task App_card_name_has_no_redundant_title_tooltip()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // Then: the card's heading carries no title attribute
        // The name is already visible on the card, so the heading needs no native title tooltip.
        var headingTitle = await apps.Page
            .GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "web-stack", Exact = true })
            .GetAttributeAsync("title");

        headingTitle.Should().BeNull("because the app name is shown on the card");
    }

    [Fact]
    public async Task Shows_running_apps_with_running_state()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // Then: a card the runtime reports as up is shown running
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
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // Then: a card with no running container is shown stopped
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
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // Then: a stack with one stopped container is still shown running
        // partial-stack keeps one of its two containers stopped; the stack still counts as running.
        await apps.WaitForStateAsync("partial-stack", AppsPage.RunningState);
        (await apps.CardInState("partial-stack", AppsPage.RunningState).IsVisibleAsync())
            .Should().BeTrue("because a stack with a running container is shown as running");
    }

    [Fact]
    public async Task Stack_with_failing_containers_shows_a_problem_badge_per_service()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // Then: the badge names every failing service, in service-name order
        // crash-stack has one crashed, one crash-looping and one unhealthy service; the badge
        // names every failing service, in service-name order.
        await apps.WaitForProblemBadgeAsync(
            "crash-stack",
            "crashed: Crashed (exit code 7); looping: Crash-looping (last exit code 5); sick: Unhealthy (health check failing)");

        // Then: and that stack's icon is darkened like a stopped one
        // The app counts as running (a container is up), but its icon darkens like a stopped one.
        var icon = apps.CardIcon("crash-stack");
        var filter = await icon.EvaluateAsync<string>("(el) => getComputedStyle(el).filter");
        filter.Should().Contain("brightness", "because an app with a problem shows a darkened icon");
    }

    [Fact]
    public async Task Container_with_failed_start_shows_a_problem_badge()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // Then: a container whose start failed says so, with its exit code
        // A failed 'docker run' leaves the container 'created' with the failure exit code.
        await apps.WaitForProblemBadgeAsync("e2e-failed-start", "Failed to start (exit code 127)");

        // Then: and its icon is darkened
        var icon = apps.CardIcon("e2e-failed-start");
        var filter = await icon.EvaluateAsync<string>("(el) => getComputedStyle(el).filter");
        filter.Should().Contain("brightness", "because a failed start leaves a darkened icon");
    }

    [Fact]
    public async Task Never_started_and_paused_containers_are_darkened_without_a_problem()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // Then: neither of them is badged as a problem
        // A container that was created but never started, and a paused container, are stopped
        // on purpose: darkened like stopped apps, but without a problem badge.
        await apps.WaitForAppAsync("e2e-never-started");
        await apps.WaitForAppAsync("e2e-paused");

        (await apps.CardProblemBadge("e2e-never-started").CountAsync())
            .Should().Be(0, "because a never-started container has no exit code yet");
        (await apps.CardProblemBadge("e2e-paused").CountAsync())
            .Should().Be(0, "because a paused container is stopped on purpose");

        // Then: both are darkened like a stopped card
        foreach (var name in new[] { "e2e-never-started", "e2e-paused" })
        {
            var filter = await apps.CardIcon(name).EvaluateAsync<string>("(el) => getComputedStyle(el).filter");
            filter.Should().Contain("brightness", "because a stopped app shows a darkened icon");
        }
    }

    [Fact]
    public async Task Healthy_apps_show_no_problem_badge()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // Then: a running app the runtime finds healthy carries no badge
        // Running apps without a problem show no badge.
        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);
        await apps.WaitForStateAsync("e2e-standalone", AppsPage.RunningState);

        (await apps.CardProblemBadge("web-stack").CountAsync())
            .Should().Be(0, "because a healthy running app has no problem");
        (await apps.CardProblemBadge("e2e-standalone").CountAsync())
            .Should().Be(0, "because a healthy running app has no problem");
    }

    [Fact]
    public async Task A_service_the_runtime_is_still_bringing_up_makes_its_card_transitioning()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;

        // Asked at the wire before any page exists, so nothing this client did can explain the answer.
        // 'warm-stack' has a health check whose start period outlives the run, so the daemon keeps
        // answering 'Up … (health: starting)' for that one service while the other is simply up. That
        // marker is the runtime's own word for 'not ready yet': it needs no timer, no remembered
        // request and no client that asked, and a second reader gets the same answer.
        // Then: a client that asked for nothing is told the card is in motion, and no problem
        using var client = new ScenarioApiClient(environment);
        var card = await WaitUntilCardStateAsync(client, WarmStackKey, "transitioning", cancellationToken);

        card.GetProperty("problem").ValueKind.Should().Be(JsonValueKind.Null,
            "because a health check that has not accepted a container yet is not a problem with the app");
        card.GetProperty("services").EnumerateArray()
            .Select(service => service.GetProperty("name").GetString())
            .Should().BeEquivalentTo(["gateway", "indexer"],
                "because the card is its whole stack, and the same response that says it is in motion names its services");

        // When: the same card is looked at in the page
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        await apps.WaitForStateAsync("warm-stack", AppsPage.TransitioningState);

        // Then: its card carries the in-flight bar and nothing else
        // The card says what the reading says: the same progress affordance a verb in flight uses, on a
        // page that asked for nothing. Nothing is darkened and nothing is badged - a card the runtime is
        // bringing up is a card with something on it, and nothing is wrong with it.
        (await apps.CardProgressBar("warm-stack").CountAsync())
            .Should().Be(1, "because the runtime is still bringing this card up");
        (await apps.CardProblemBadge("warm-stack").CountAsync())
            .Should().Be(0, "because being in motion is not being broken");

        var filter = await apps.CardIcon("warm-stack").EvaluateAsync<string>("(el) => getComputedStyle(el).filter");
        filter.Should().NotContain("brightness", "because a card the runtime is bringing up is not a card with nothing on it");

        // When: that card's menu is opened
        // Its verbs follow 'not stopped' rather than 'settled': a stack that is partly up is a stack a
        // person may well want to stop, and it never needs a second start.
        var menu = await apps.OpenCardMenuAsync("warm-stack");
        // Then: it needs a Stop and never a Start
        (await AppsPage.MenuItem(menu, "Start").IsDisabledAsync())
            .Should().BeTrue("because the runtime is already bringing this stack up");
        (await AppsPage.MenuItem(menu, "Stop").IsDisabledAsync())
            .Should().BeFalse("because a stack that is partly up is still a stack that can be stopped");
        await apps.CloseMenuAsync(menu);

        // Then: a settled card carries no bar and no in-between state
        // A settled card carries none of it: no bar, no in-between state.
        await apps.WaitForStateAsync("web-stack", AppsPage.RunningState);
        (await apps.CardProgressBar("web-stack").CountAsync())
            .Should().Be(0, "because nothing is in motion on a card the runtime reports as running");
    }

    /// <summary>
    /// Polls the app list until one card reports the given state, and answers with that card. The state
    /// comes from the runtime, so a scenario's containers need a moment after it starts - and this is the
    /// claim being asserted, not a step to skip past.
    /// </summary>
    static async Task<JsonElement> WaitUntilCardStateAsync(
        ScenarioApiClient client, string cardKey, string state, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(AppsPage.StateChangeTimeoutMs);

        while (true)
        {
            var apps = await client.GetAppsAsync(cancellationToken);
            var card = apps.EnumerateArray()
                .FirstOrDefault(app => app.GetProperty("key").GetString() == cardKey);

            if (card.ValueKind is not JsonValueKind.Undefined
                && card.GetProperty("state").GetString() == state)
                return card;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"The card '{cardKey}' never reported state '{state}'.");

            await Task.Delay(200, cancellationToken);
        }
    }

    [Fact]
    public async Task Stopped_app_icon_is_darkened_with_a_stop_glyph_that_becomes_play_on_hover()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("adguard", AppsPage.RunningState);

        var icon = apps.CardIconImage("adguard");
        // When: a running card is stopped from its menu
        var menu = await apps.OpenCardMenuAsync("adguard");
        await AppsPage.MenuItem(menu, "Stop").ClickAsync();

        // Then: the bar appears and the icon darkens while the stop is in flight
        // This card shows a progress bar while its stop is in flight, and its icon darkens as soon as
        // the stop is initiated — before the daemon reports the state.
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

        // Then: the idle stopped card shows a stop glyph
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

        // When: that card is hovered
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

        // Then: the play glyph takes the place of the stop glyph
        playOpacity.Should().Be("1", "because hovering a stopped app's card reveals its play glyph");
        (await stopGlyph.EvaluateAsync<string>("(el) => getComputedStyle(el).opacity"))
            .Should().Be("0", "because the stop glyph is hidden while the play glyph is shown");

        await overlay.ClickAsync();
        await apps.WaitForStateAsync("adguard", AppsPage.RunningState);
        context.Pages.Count.Should().Be(1, "because the app has no url to open");
    }
}
