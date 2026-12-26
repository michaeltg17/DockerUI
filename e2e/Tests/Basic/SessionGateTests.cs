using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// The window between loading the page and knowing who is looking at it. The session check decides who owns
/// the panel below the top bar - the app list or the login page - and nothing else: the bar is there from
/// the first paint, and an apps request that fails while the sign-in is still unknown is not an answer
/// about the Docker daemon. Both halves of that were the reported blink (#260).
///
/// <para>
/// These tests are the ones that need the fixture's route recorder, which holds requests for as long as the
/// test does; the delay they install on the session endpoint is scoped to the page, so the environment's
/// next test sees no trace of it.
/// </para>
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class SessionGateTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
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
        // Given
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

        // When: the page is reloaded while the session check is held open
        await apps.ReloadCommitAsync();

        // Then: the page keeps its top bar, sampled rather than waited for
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

        // Then: the check really was held open and the page was read inside that window
        sessionCheckAnswered.Should().BeTrue("because the session check really was held open");
        sightings.Should().NotBeEmpty("because the page was read while the check was open");

        // Then: the bar comes back before the check answers, and stays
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

        // Then: the check's answer still owns the panel below the bar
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
        // Given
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

        // Then: the panel does not blame the daemon while the sign-in is unknown
        (await apps.LoadError.CountAsync())
            .Should().Be(0,
                "because the apps request failed while the session was unknown, and that is not an answer about the daemon");

        // Then: once the session answers, the panel answers too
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
}
