using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// End-to-end tests for the 'new' tag on newly detected docker apps: the dashboard's
/// first observation of the app list is the baseline (tagging nothing), a stack that
/// appears later is tagged 'new' until the user's first interaction with its card, and
/// the tag survives reloads in between. The observation lives in the state file the
/// dashboard writes for itself (appstate.json, in its state directory), so the test
/// deletes that file to make the dashboard observe from scratch, stops a leftover stack,
/// and waits for the fresh baseline before it brings the stack up.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class NewAppTagScenarioTests(BasicEnvironment environment, BrowserFixture browser) : IClassFixture<BasicEnvironment>
{
    static readonly string NewStackDirectory = Paths.CombineE2e("scenarios/basic/stacks/new-stack");
    const string NewStackName = "new-stack";

    [Fact]
    public async Task A_newly_detected_docker_app_carries_a_new_tag_until_the_first_interaction()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // A crashed previous run may have left the stack up: it must be absent when the
        // dashboard re-baselines, and compose down is a no-op when it is already down.
        await DockerCli.EnsureSucceededAsync(NewStackDirectory, ["compose", "down"], cancellationToken);

        // A previous run left the stack it brought up in the observed baseline; drop the
        // dashboard's record so it re-baselines on its next poll.
        await environment.DeleteAppStateAsync(cancellationToken);

        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // The dashboard re-observes the apps it sees (and writes the baseline) on every
        // poll, so wait for the reset to land: the baseline is back and no longer includes
        // the stack the test brings up later. The baseline is a list of card keys, so the
        // stack shows up as 'Docker:new-stack' once it is observed.
        await WaitUntilBaselineExcludesAsync($"Docker:{NewStackName}", cancellationToken);

        // The baseline covers every app the dashboard already sees, so none of them is
        // tagged.
        (await apps.NewTag("web-stack").CountAsync())
            .Should().Be(0, "because the baseline tags none of the apps it already sees");

        try
        {
            // A stack the scenario did not bring up is detected after the baseline and
            // shows the 'new' tag (which lands a render after the card itself).
            await DockerCli.EnsureSucceededAsync(NewStackDirectory, ["compose", "up", "-d"], cancellationToken);
            await apps.WaitForAppAsync(NewStackName);
            await apps.NewTag(NewStackName).WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = AppsPage.StateChangeTimeoutMs });

            // The tag persists across reloads until the first interaction...
            await apps.Page.ReloadAsync();
            await apps.WaitForAppAsync(NewStackName);
            await apps.NewTag(NewStackName).WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = AppsPage.StateChangeTimeoutMs });

            // ...and the first interaction with the card clears it.
            var menu = await apps.OpenCardMenuAsync(NewStackName);
            await AppsPage.MenuItem(menu, "View logs").ClickAsync();
            await apps.NewTag(NewStackName).WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

            // The app stays remembered on later visits.
            await apps.ClickDialogBackdropAsync();
            await apps.Page.ReloadAsync();
            await apps.WaitForAppAsync(NewStackName);
            (await apps.NewTag(NewStackName).CountAsync())
                .Should().Be(0, "because the app is remembered after the interaction");
        }
        finally
        {
            await DockerCli.EnsureSucceededAsync(NewStackDirectory, ["compose", "down"], cancellationToken);
        }
    }

    /// <summary>
    /// Polls the state file inside the dashboard until its observed baseline is back after the reset
    /// and no longer includes the given card key. The dashboard rewrites the file on the poll after it
    /// finds it gone, and the stack this test brings up later is not in what it writes then.
    /// </summary>
    async Task WaitUntilBaselineExcludesAsync(string excludedKey, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(AppsPage.StateChangeTimeoutMs / 1000);

        while (DateTime.UtcNow < deadline)
        {
            var raw = await environment.ReadAppStateAsync(cancellationToken);

            try
            {
                // The save rewrites the file in place, so a read can land on a truncated
                // document; that reads as 'not written yet' and the next poll retries.
                if (JsonNode.Parse(raw ?? "null")?["KnownApps"] is JsonArray baseline &&
                    !baseline.Select(node => node?.GetValue<string>()).Contains(excludedKey, StringComparer.Ordinal))
                {
                    return;
                }
            }
            catch (JsonException)
            {
            }

            await Task.Delay(500, cancellationToken);
        }

        throw new TimeoutException($"The dashboard's observed baseline still includes '{excludedKey}' after the reset.");
    }
}
