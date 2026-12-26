using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// End-to-end tests for the 'new' tag on cards that appeared after the dashboard's first observation:
/// that first observation is the baseline (tagging nothing), anything the dashboard sees later is
/// tagged 'new' until the user's first interaction with its card, and the tag survives reloads in
/// between. The observation is the same for every kind of card - a compose stack the daemon reports, a
/// shortcut an operator adds through its dialog - because it is made of card keys, and the tag is what
/// makes a new card findable in a grid of familiar ones. The record lives in the state file the
/// dashboard writes for itself (appstate.json, in its state directory), so a test deletes that file to
/// make the dashboard observe from scratch, takes the card it wants to appear out of the way first, and
/// waits for the fresh baseline before it brings the card up.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class NewAppTagScenarioTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
{
    /// <summary>
    /// Starts and ends each test from the settings the environment was brought up with. That
    /// environment is a collection fixture - one dashboard and its demo stacks for the whole run -
    /// and its settings file is a fixture tracked in git, so a test that changed one and never put it
    /// back would change it for every test that follows. See <see cref="ScenarioStateGuard"/>.
    /// </summary>
    public ValueTask InitializeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    static readonly string NewStackDirectory = Paths.CombineE2e("scenarios/basic/stacks/new-stack");
    const string NewStackName = "new-stack";

    [Fact]
    public async Task A_newly_detected_docker_app_carries_a_new_tag_until_the_first_interaction()
    {
        // Given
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

        // Then: the baseline tags none of the cards it already sees
        // The baseline covers every app the dashboard already sees, so none of them is
        // tagged.
        (await apps.NewTag("web-stack").CountAsync())
            .Should().Be(0, "because the baseline tags none of the apps it already sees");

        try
        {
            // When: a stack the dashboard has never seen is brought up
            // A stack the scenario did not bring up is detected after the baseline and
            // shows the 'new' tag (which lands a render after the card itself).
            await DockerCli.EnsureSucceededAsync(NewStackDirectory, ["compose", "up", "-d"], cancellationToken);
            await apps.WaitForAppAsync(NewStackName);
            // Then: its card carries the new tag
            await apps.NewTag(NewStackName).WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = AppsPage.StateChangeTimeoutMs });

            // Then: the tag survives a reload
            // The tag persists across reloads until the first interaction...
            await apps.Page.ReloadAsync();
            await apps.WaitForAppAsync(NewStackName);
            await apps.NewTag(NewStackName).WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = AppsPage.StateChangeTimeoutMs });

            // When: the first interaction with that card happens
            // ...and the first interaction with the card clears it.
            var menu = await apps.OpenCardMenuAsync(NewStackName);
            await AppsPage.MenuItem(menu, "View logs").ClickAsync();
            // Then: the tag is gone
            await apps.NewTag(NewStackName).WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

            // Then: the card stays remembered on a later visit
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

    [Fact]
    public async Task A_shortcut_added_after_the_baseline_carries_the_same_tag()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        const string name = "E2E New Tag Shortcut";
        const string cardKey = "Shortcut:E2E New Tag Shortcut";

        // A crashed previous run may have left the shortcut behind: it must be gone when the dashboard
        // re-baselines, and the delete is a no-op when it already is.
        using var client = new ScenarioApiClient(environment);
        using var removeLeftover = await client.DeleteShortcutAsync(name, cancellationToken);
        await WaitUntilCardIsGoneAsync(client, cardKey, cancellationToken);

        await environment.DeleteAppStateAsync(cancellationToken);

        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // The reset has landed: the baseline is back and does not know this card, so the card this
        // test creates next is the one thing that can be tagged.
        await WaitUntilBaselineExcludesAsync(cardKey, cancellationToken);

        try
        {
            // When: a shortcut is added through its dialog
            // A shortcut added through its dialog is a card that just appeared, and it is tagged like
            // one: the same cue for a link someone typed as for a stack that was just deployed.
            var dialog = await apps.OpenAddEditShortcutDialogAsync();
            await dialog.FillAsync(name, "https://example.com/new");
            await dialog.SubmitAsync();

            // Then: its card carries the same new tag
            await apps.WaitForAppAsync(name);
            await apps.NewTag(name).WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = AppsPage.StateChangeTimeoutMs });
            (await apps.NewTag(name).IsVisibleAsync())
                .Should().BeTrue("because a shortcut that was not in the baseline is tagged as new");

            // Then: the tag survives a reload
            // The tag persists across reloads until the first interaction with the card...
            await apps.Page.ReloadAsync();
            await apps.WaitForAppAsync(name);
            await apps.NewTag(name).WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = AppsPage.StateChangeTimeoutMs });

            // When: the card's Edit is opened
            // ...and any action in the card's menu is that interaction: Edit opens the dialog, and the
            // tag is gone behind it.
            await apps.OpenEditDialogAsync(name);
            // Then: the tag is gone behind the dialog
            await apps.NewTag(name).WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });
            (await apps.NewTag(name).CountAsync())
                .Should().Be(0, "because opening the card's dialog is the first interaction that clears the tag");
            await apps.ClickDialogBackdropAsync();
        }
        finally
        {
            using var removeShortcut = await client.DeleteShortcutAsync(name, cancellationToken);
        }
    }

    /// <summary>Waits until the dashboard no longer lists the given card.</summary>
    static async Task WaitUntilCardIsGoneAsync(ScenarioApiClient client, string cardKey, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (true)
        {
            var apps = await client.GetAppsAsync(cancellationToken);

            if (apps.EnumerateArray().All(card => card.GetProperty("key").GetString() != cardKey))
                return;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"The dashboard still lists the card '{cardKey}'.");

            await Task.Delay(TimeSpan.FromSeconds(0.5), cancellationToken);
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
