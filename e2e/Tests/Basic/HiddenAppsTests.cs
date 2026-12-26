using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using System.Text.Json;
using Xunit;
using static E2E.Tests.Basic.ScenarioTestHelpers;

namespace E2E.Tests.Basic;

/// <summary>
/// Hiding a card: it leaves the grid, appears in the hidden-apps dialog, and comes back without the cards
/// around it flashing. Hidden is one setting - <c>DockerUI:Apps[key].Hidden</c> - whether the card came
/// from a container, a shortcut or a scan, so this is the same behaviour on the kinds of card the basic
/// scenario can produce.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class HiddenAppsTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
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
    public async Task Hiding_an_app_moves_it_to_the_hidden_apps_dialog()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // When: the card is hidden from its own menu
        // Hiding from the app's own menu removes its card from the dashboard.
        await apps.HideAppAsync("web-stack");
        // Then: the card leaves the grid
        (await apps.Card("web-stack").CountAsync()).Should().Be(0, "because the app was hidden");

        // When: the hidden-apps dialog is opened
        // The dashboard menu's "View hidden apps" then lists it.
        // Then: the dialog lists the hidden card
        var dialog = await apps.OpenHiddenAppsDialogAsync();
        await dialog.Root.WaitForAsync();
        await dialog.Root
            .GetByText("web-stack", new LocatorGetByTextOptions { Exact = true })
            .WaitForAsync();

        // When: the card is shown from the dialog
        // Showing it from the dialog brings the card back to the dashboard.
        // Then: the card is back on the dashboard
        await dialog.ShowAppAsync("web-stack");
        await apps.WaitForAppAsync("web-stack");

        // Then: and the hidden override is gone from the settings file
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
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // When: a shortcut is added
        const string name = "E2E Eta";
        await apps.CreateShortcutAsync(name, "https://example.com/eta");
        // Then: its card appears on the grid
        await apps.WaitForAppAsync(name);

        // When: the shortcut is hidden from its own menu
        // Hiding from the shortcut's own menu removes its card from the dashboard.
        await apps.HideAppAsync(name);
        // Then: its card leaves the grid
        (await apps.Card(name).CountAsync()).Should().Be(0, "because the shortcut was hidden");

        // Then: the hidden flag is stored as a per-card setting under the shortcut's key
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

        // When: the hidden-apps dialog is opened
        // The dashboard menu's "View hidden apps" then lists it.
        // Then: the dialog lists the shortcut
        var dialog = await apps.OpenHiddenAppsDialogAsync();
        await dialog.Root.WaitForAsync();
        await dialog.Root
            .GetByText(name, new LocatorGetByTextOptions { Exact = true })
            .WaitForAsync();

        // When: the shortcut is shown again
        // Showing it from the dialog brings the card back to the dashboard.
        await dialog.ShowAppAsync(name);

        // Close the dialog so the card menu is clickable again.
        await apps.ClickDialogBackdropAsync();
        await dialog.WaitClosedAsync();

        // Then: its card is back on the dashboard
        await apps.WaitForAppAsync(name);
        await apps.DeleteShortcutAsync(name);
    }

    [Fact]
    public async Task Hidden_apps_dialog_keeps_its_size_when_an_app_is_reshown()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);

        // Hide an app so the dialog has a card that can disappear.
        await apps.HideAppAsync("solo-stack");

        var dialog = await apps.OpenHiddenAppsDialogAsync();
        var showButton = dialog.ShowButton("solo-stack");
        await showButton.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // When: the dialog's only entry is shown again
        // Reshowing the app empties the list, but the dialog must keep the size it opened with.
        var heightBefore = await DialogHeightAsync(dialog.Root);
        await dialog.ShowAppAsync("solo-stack");
        await showButton.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        // Then: the dialog keeps the size it opened with
        (await DialogHeightAsync(dialog.Root)).Should()
            .Be(heightBefore, "because the hidden apps dialog keeps the size it opened with");

        await dialog.CloseAsync();
    }

    [Fact]
    public async Task Reshowing_a_hidden_app_does_not_flash_the_cards()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("solo-stack", AppsPage.RunningState);

        await apps.HideAppAsync("solo-stack");

        var dialog = await apps.OpenHiddenAppsDialogAsync();
        var showButton = dialog.ShowButton("solo-stack");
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

        // When: the show button is clicked
        await showButton.ClickAsync();

        // Then: the card stays at full opacity while the request is in flight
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
}
