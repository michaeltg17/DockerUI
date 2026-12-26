using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using Xunit;

namespace E2E.Tests.ErrorScenario;

/// <summary>
/// End-to-end tests against a DockerUI instance whose Docker socket is unreachable:
/// the UI must show its error state instead of crashing.
/// </summary>
[Trait("Scenario", "error")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class ErrorScenarioTests(ErrorEnvironment environment, BrowserFixture browser) : IClassFixture<ErrorEnvironment>
{
    [Fact]
    public async Task Shows_error_state_when_daemon_unreachable()
    {
        // When: a browser opens the dashboard whose socket is not there
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // Then: the error state is shown, with a retry offered
        await apps.LoadError.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        await apps.RetryButton.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs, State = WaitForSelectorState.Visible });
        (await apps.RetryButton.IsVisibleAsync())
            .Should().BeTrue("because the error state offers a retry");
    }

    [Fact]
    public async Task Logs_dialog_shows_error_when_daemon_unreachable()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.LoadError.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // When: the dashboard logs are opened
        var menu = await apps.OpenDashboardMenuAsync();
        await AppsPage.MenuItem(menu, "View logs").ClickAsync();

        var dialog = await apps.OpenLogsDialogAsync("Docker UI logs");

        // Then: the dialog says the daemon could not be reached
        var daemonError = dialog.Root.GetByText("Could not reach the Docker daemon");
        await daemonError.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await daemonError.IsVisibleAsync())
            .Should().BeTrue("because the logs dialog must surface the daemon failure");
    }

    [Fact]
    public async Task Retry_refetches_and_stays_in_error_state()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.LoadError.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // When: the retry button is clicked
        // The click is dispatched before React unmounts the error state for the
        // refetch, so arm the request waiter first; it only matches requests
        // fired from now on, proving the click triggered a new fetch.
        var refetch = apps.Page.WaitForRequestAsync(
            "**/api/apps",
            new PageWaitForRequestOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        await apps.RetryButton.ClickAsync();
        await refetch;

        // Then: the error state comes back after the refetch
        // The refetch fails against the unreachable daemon, so the error state
        // and the Retry button must be re-established. The regression this
        // guards against is the apps cache wrongly settling on 'success' with
        // an empty list, which swaps the error panel for the empty-dashboard
        // message - a permanent swap any sample in the settle window catches,
        // while a momentary re-render blip does not fail the assertion.
        await apps.LoadError.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        await apps.RetryButton.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs, State = WaitForSelectorState.Visible });

        var cancellationToken = TestContext.Current.CancellationToken;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            // Then: the dashboard never settles on the empty-apps message
            (await apps.EmptyDashboardMessage.IsVisibleAsync())
                .Should().BeFalse("because a failed refetch must not settle the dashboard on the empty-apps state");
            await Task.Delay(400, cancellationToken);
        }

        // Then: the error state is still up
        (await apps.LoadError.IsVisibleAsync())
            .Should().BeTrue("because a refetch against an unreachable daemon keeps the error state up");
    }
}
