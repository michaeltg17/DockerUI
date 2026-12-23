using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// End-to-end coverage for the color a card wears. A color has two answers, and these tests keep them
/// apart: the one a person chose, which is a setting of the card ('DockerUI:Apps[&lt;key&gt;].Color')
/// and belongs to the card through a rename, and the one the dashboard derives from the card's identity,
/// which is never stored and which 'Auto' in a dialog is the way back to. A new shortcut is where the
/// two used to be confused: the dialog previewed one color and the card came back wearing another, and
/// a card that looks like its neighbours is a card nobody finds in the grid.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class CardColorScenarioTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
{
    /// <summary>
    /// Starts and ends each test from the settings the environment was brought up with. That
    /// environment is a collection fixture - one dashboard and nine demo stacks for the whole run -
    /// and its settings file is a fixture tracked in git, so a test that changed one and never put it
    /// back would change it for every test that follows. See <see cref="ScenarioStateGuard"/>.
    /// </summary>
    public ValueTask InitializeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    /// <summary>The stack the basic scenario always runs, present so the grid is not empty.</summary>
    const string StackName = "web-stack";

    /// <summary>A hue the dialog offers (its swatches are 15 degrees apart) and a derived hue is unlikely to equal.</summary>
    const int ChosenHue = 300;

    static readonly TimeSpan SettingsWriteTimeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_new_shortcut_keeps_the_color_chosen_in_the_dialog()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        const string name = "E2E Chosen Color";

        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync(StackName);

        var dialog = await apps.OpenAddShortcutDialogAsync(name, "https://example.com/color");

        // The dialog says what the card will be: the swatch that is picked is marked as the card's
        // answer, and the tile above the fields wears that same color.
        await AppsPage.ChooseDialogColorAsync(dialog, ChosenHue);
        (await AppsPage.MarkedDialogColorAsync(dialog))
            .Should().Be(ChosenHue, "because the picked swatch is marked as the card's answer");
        (await AppsPage.DialogPreviewColorAsync(dialog))
            .Should().Be(ChosenHue, "because the preview tile wears the color the card will wear");
        var previewPaint = await AppsPage.DialogPreviewPaintAsync(dialog);
        previewPaint.Should().NotBeNullOrWhiteSpace("because the preview tile is a painted tile");

        await AppsPage.SubmitShortcutDialogAsync(dialog);
        await apps.WaitForAppAsync(name);

        try
        {
            (await apps.CardColorAsync(name))
                .Should().Be(ChosenHue, "because the card in the grid is the color the dialog showed");
            (await apps.CardPaintAsync(name))
                .Should().Be(previewPaint, "because the card renders the same color the preview tile rendered");

            using var client = new HttpClient();
            var (worn, storedOverride) = (await GetCardsAsync(client, cancellationToken))[ShortcutKey(name)];
            worn.Should().Be(ChosenHue, "because the api reports the chosen color for the card");
            storedOverride.Should().Be(ChosenHue, "because a chosen color is the operator's own setting");

            var entry = await WaitForAppEntryAsync(
                ShortcutKey(name),
                entry => entry?.TryGetProperty("Color", out _) == true,
                "the chosen color was stored with the card",
                cancellationToken);
            entry!.Value.GetProperty("Color").GetInt32()
                .Should().Be(ChosenHue, "because the color a person chose is a setting of the card");
        }
        finally
        {
            await apps.DeleteShortcutAsync(name);
        }
    }

    [Fact]
    public async Task A_new_shortcut_starts_in_a_color_no_other_card_wears()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        const string name = "E2E Distinct Color";

        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync(StackName);

        // Nobody picked a color, so the dialog picked one: the choice farthest from every color the grid
        // is already showing. A card nobody can tell apart from its neighbours hides in the grid.
        using var client = new HttpClient();
        var wornByOthers = (await GetCardsAsync(client, cancellationToken)).Values.Select(card => card.Color).ToArray();
        wornByOthers.Should().NotBeEmpty("because the scenario's own cards are on the grid");

        var dialog = await apps.OpenAddShortcutDialogAsync(name, "https://example.com/distinct");

        var suggested = await AppsPage.DialogPreviewColorAsync(dialog);
        suggested.Should().NotBeNull("because the dialog opens with a color, not with a neutral tile");
        wornByOthers.Should().NotContain(suggested!.Value,
            "because the color a new card starts in is chosen away from every color already worn");

        await AppsPage.SubmitShortcutDialogAsync(dialog);
        await apps.WaitForAppAsync(name);

        try
        {
            (await apps.CardColorAsync(name))
                .Should().Be(suggested.Value, "because the card is created with the color the dialog showed, unchanged");
        }
        finally
        {
            await apps.DeleteShortcutAsync(name);
        }
    }

    [Fact]
    public async Task A_card_on_the_color_it_derives_says_so_in_its_dialog()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        const string name = "E2E Derived Color";
        const string key = "Shortcut:E2E Derived Color";

        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync(StackName);

        // A shortcut made by the api with no color member: this is a card that has never had a color
        // chosen, which is what 'Auto' has to mean. (The dialog's own create always chooses one.)
        using var client = new HttpClient();
        await CreateShortcutAsync(client, name, "https://example.com/derived", color: null, cancellationToken);
        await apps.WaitForAppAsync(name);

        try
        {
            await WaitForAppEntryAsync(key, entry => entry is null || !entry.Value.TryGetProperty("Color", out _),
                "the card has no color of its own", cancellationToken);

            var (derived, wornOverride) = (await GetCardsAsync(client, cancellationToken))[key];
            wornOverride.Should().BeNull("because while nothing is set the card has no color of its own");

            (await apps.CardColorAsync(name))
                .Should().Be(derived, "because the card wears the color the dashboard derives from its identity");
            var derivedPaint = await apps.CardPaintAsync(name);
            derivedPaint.Should().NotBeNullOrWhiteSpace("because the card is a painted tile");

            // The form starts from what was set, not from what the card shows, so it opens on 'Auto' -
            // and an untouched save writes nothing, which is what stops a derived hue becoming stored.
            await apps.OpenEditDialogAsync(name);
            var dialog = apps.ShortcutDialog($"Edit {name}");
            (await AppsPage.MarkedDialogColorAsync(dialog))
                .Should().BeNull("because 'Auto' is marked while the card has no color of its own");

            await AppsPage.ChooseDialogColorAsync(dialog, ChosenHue);
            (await AppsPage.DialogPreviewColorAsync(dialog))
                .Should().Be(ChosenHue, "because the tile previews the color the card would take");
            await AppsPage.SaveEditAsync(dialog);

            await WaitUntilCardColorAsync(client, key, ChosenHue, cancellationToken);
            (await GetCardsAsync(client, cancellationToken))[key].ColorOverride
                .Should().Be(ChosenHue, "because the color picked in the dialog is the operator's setting");

            (await apps.CardColorAsync(name))
                .Should().Be(ChosenHue, "because a chosen color wins over the derived one");
            (await apps.CardPaintAsync(name)).Should().NotBe(derivedPaint,
                "because a chosen color changes what the card actually renders");
            var stored = await WaitForAppEntryAsync(key, entry => entry?.TryGetProperty("Color", out _) == true,
                "the chosen color was stored", cancellationToken);
            stored!.Value.GetProperty("Color").GetInt32().Should().Be(ChosenHue);

            // Reopening the dialog shows which answer the card holds, and 'Auto' is the way back: the
            // member is gone from the file and the card wears its derived color again.
            await apps.OpenEditDialogAsync(name);
            var again = apps.ShortcutDialog($"Edit {name}");
            (await AppsPage.MarkedDialogColorAsync(again))
                .Should().Be(ChosenHue, "because the dialog prefills from the color that was set, not from a neutral one");

            await AppsPage.ChooseDialogColorAutoAsync(again);
            await AppsPage.SaveEditAsync(again);

            await WaitUntilCardColorAsync(client, key, derived, cancellationToken);
            (await GetCardsAsync(client, cancellationToken))[key].ColorOverride
                .Should().BeNull("because 'Auto' removed the override, it did not store the derived hue");

            (await apps.CardColorAsync(name))
                .Should().Be(derived, "because the card is back to the color its identity derives");
            (await apps.CardPaintAsync(name)).Should().Be(derivedPaint,
                "because taking the color back renders the derived color, the same pixels as before");
            await WaitForAppEntryAsync(key, entry => entry is null || !entry.Value.TryGetProperty("Color", out _),
                "the color member was removed from the settings", cancellationToken);
        }
        finally
        {
            await apps.DeleteShortcutAsync(name);
        }
    }

    [Fact]
    public async Task Renaming_a_shortcut_moves_its_card_settings_to_the_new_key()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        const string oldName = "E2E Renamed Away";
        const string newName = "E2E Renamed To";
        const string oldKey = "Shortcut:E2E Renamed Away";
        const string newKey = "Shortcut:E2E Renamed To";

        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync(StackName);

        // A color chosen for the card, and a card the operator hid: both are settings of the card, and a
        // shortcut's card key is its name, so renaming it is the test of where those settings live.
        var dialog = await apps.OpenAddShortcutDialogAsync(oldName, "https://example.com/rename");
        await AppsPage.ChooseDialogColorAsync(dialog, ChosenHue);
        await AppsPage.SubmitShortcutDialogAsync(dialog);
        await apps.WaitForAppAsync(oldName);

        var menu = await apps.OpenCardMenuAsync(oldName);
        await AppsPage.MenuItem(menu, "Hide").ClickAsync();
        await apps.Card(oldName).WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Hidden, Timeout = AppsPage.StateChangeTimeoutMs });

        using var client = new HttpClient();
        await RenameShortcutAsync(client, oldName, newName, cancellationToken);

        try
        {
            // Both settings are filed under the new key and nothing is left under the old one: the
            // renamed card is still hidden, and it still wears the color that was chosen for it.
            var entry = await WaitForAppEntryAsync(
                newKey,
                entry => entry?.TryGetProperty("Color", out _) == true && entry.Value.GetProperty("Hidden").GetBoolean(),
                "the card's color and hidden state moved to the new key",
                cancellationToken);
            entry!.Value.GetProperty("Color").GetInt32()
                .Should().Be(ChosenHue, "because the chosen color belongs to the card, not to its old name");

            using (var document = await environment.ReadSettingsDocumentAsync(cancellationToken))
                ScenarioSettingsJson
                    .Records(document.RootElement, "Apps")
                    .Should().NotContain(record =>
                        record.GetProperty(ScenarioSettingsJson.KeyMember).GetString() == oldKey,
                        "because the entry moved rather than being copied and left behind");

            using var hidden = await client.GetAsync(new Uri(environment.BaseUrl, "api/apps/hidden"), cancellationToken);
            hidden.EnsureSuccessStatusCode();
            using var hiddenDocument = JsonDocument.Parse(await hidden.Content.ReadAsStringAsync(cancellationToken));

            var card = hiddenDocument.RootElement.EnumerateArray()
                .Single(app => string.Equals(app.GetProperty("key").GetString(), newKey, StringComparison.Ordinal));
            card.GetProperty("color").GetInt32()
                .Should().Be(ChosenHue, "because the hidden card is shown in its own list with its color");
            card.GetProperty("colorOverride").GetInt32().Should().Be(ChosenHue);
        }
        finally
        {
            // Nothing of this test survives in the scenario's settings: the color and the hidden state
            // go back, which prunes the entry, and then the shortcut itself is gone.
            await SetCardSettingsAsync(client, newKey, """{"color":null}""", cancellationToken);
            await SetVisibilityAsync(client, newKey, hidden: false, cancellationToken);
            await DeleteShortcutAsync(client, newName, cancellationToken);
            await WaitForAppEntryAsync(newKey, entry => entry is null,
                "the card's settings entry is gone with the card", cancellationToken);
        }
    }

    static string ShortcutKey(string name) => $"Shortcut:{name}";

    /// <summary>The color and the stored color override the api reports for every card, by card key.</summary>
    async Task<Dictionary<string, (int Color, int? ColorOverride)>> GetCardsAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(new Uri(environment.BaseUrl, "api/apps"), cancellationToken);
        response.EnsureSuccessStatusCode();

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));

        return document.RootElement.EnumerateArray().ToDictionary(
            card => card.GetProperty("key").GetString() ?? string.Empty,
            card => (
                card.GetProperty("color").GetInt32(),
                card.TryGetProperty("colorOverride", out var stored) && stored.ValueKind != JsonValueKind.Null
                    ? stored.GetInt32()
                    : (int?)null));
    }

    /// <summary>Waits until the api reports a card wearing the given color.</summary>
    async Task WaitUntilCardColorAsync(HttpClient client, string cardKey, int hue, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.Add(SettingsWriteTimeout);

        while (true)
        {
            var cards = await GetCardsAsync(client, cancellationToken);

            if (cards.TryGetValue(cardKey, out var card) && card.Color == hue)
                return;

            if (DateTime.UtcNow >= deadline)
            {
                var last = cards.TryGetValue(cardKey, out var current)
                    ? current.Color.ToString(CultureInfo.InvariantCulture)
                    : "no card";
                throw new TimeoutException($"The card '{cardKey}' never showed the color {hue}. Last read: {last}");
            }

            await Task.Delay(TimeSpan.FromSeconds(0.5), cancellationToken);
        }
    }

    /// <summary>
    /// Waits for the scenario's settings file to hold what the dashboard was just asked for, and returns
    /// the card's entry - null when the card has no entry at all, which is what "no settings" looks like
    /// there. The dashboard rewrites this file from its own container and the host sees the write a
    /// moment later, so a stored setting is polled, never read once.
    /// </summary>
    async Task<JsonElement?> WaitForAppEntryAsync(
        string cardKey,
        Func<JsonElement?, bool> isExpected,
        string because,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.Add(SettingsWriteTimeout);

        while (true)
        {
            using var document = await environment.ReadSettingsDocumentAsync(cancellationToken);

            var match = ScenarioSettingsJson
                .Records(document.RootElement, "Apps")
                .SingleOrDefault(record => record.GetProperty(ScenarioSettingsJson.KeyMember).GetString() == cardKey);

            JsonElement? entry = match.ValueKind == JsonValueKind.Undefined ? null : match;

            if (isExpected(entry))
                // Detached from the document it was read from, which ends with this iteration.
                return entry.HasValue ? entry.Value.Clone() : null;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException(
                    $"The settings entry for '{cardKey}' never became what the test expected ({because}). " +
                    $"Last entry read: {entry?.GetRawText() ?? "<none>"}");

            await Task.Delay(TimeSpan.FromSeconds(0.5), cancellationToken);
        }
    }

#pragma warning disable CA1054 // The url is the value posted to the shortcut's url field, not a Uri to use.
    async Task CreateShortcutAsync(HttpClient client, string name, string url, int? color, CancellationToken cancellationToken)
    {
        var colorMember = color is null ? string.Empty : $",\"color\":{color.Value.ToString(CultureInfo.InvariantCulture)}";

        using var body = new StringContent(
            $$"""{"name":"{{name}}","url":"{{url}}"{{colorMember}}}""",
            Encoding.UTF8,
            "application/json");
        using var response = await client.PostAsync(new Uri(environment.BaseUrl, "api/shortcuts"), body, cancellationToken);

        // A previous run that was interrupted may have left the shortcut behind.
        response.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Conflict);
    }
#pragma warning restore CA1054

    async Task RenameShortcutAsync(HttpClient client, string oldName, string newName, CancellationToken cancellationToken)
    {
        using var body = new StringContent(
            $$"""{"name":"{{newName}}","url":"https://example.com/rename","icon":null}""",
            Encoding.UTF8,
            "application/json");
        using var response = await client.PutAsync(
            new Uri(environment.BaseUrl, $"api/shortcuts?name={Uri.EscapeDataString(oldName)}"), body, cancellationToken);

        response.EnsureSuccessStatusCode();
    }

    async Task SetCardSettingsAsync(HttpClient client, string cardKey, string json, CancellationToken cancellationToken)
    {
        using var body = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await client.PutAsync(
            new Uri(environment.BaseUrl, $"api/apps/settings?app={Uri.EscapeDataString(cardKey)}"), body, cancellationToken);

        response.EnsureSuccessStatusCode();
    }

    async Task SetVisibilityAsync(HttpClient client, string cardKey, bool hidden, CancellationToken cancellationToken)
    {
        var value = hidden ? "true" : "false";

        using var body = new StringContent($$"""{"hidden":{{value}}}""", Encoding.UTF8, "application/json");
        using var response = await client.PutAsync(
            new Uri(environment.BaseUrl, $"api/apps/visibility?app={Uri.EscapeDataString(cardKey)}"), body, cancellationToken);

        response.EnsureSuccessStatusCode();
    }

    async Task DeleteShortcutAsync(HttpClient client, string name, CancellationToken cancellationToken)
    {
        using var response = await client.DeleteAsync(
            new Uri(environment.BaseUrl, $"api/shortcuts?name={Uri.EscapeDataString(name)}"), cancellationToken);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.NoContent, HttpStatusCode.NotFound);
    }
}
