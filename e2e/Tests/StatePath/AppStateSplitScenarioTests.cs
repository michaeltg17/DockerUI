using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Xunit;

namespace E2E.Tests.StatePath;

/// <summary>
/// End-to-end coverage for the line between the two files the dashboard writes: the settings file
/// holds what its operator chose, the state file in the state directory holds what the dashboard
/// observed. Those are different records with different owners, and the point of keeping them apart
/// is what each of these tests shows - an intention never reaches the state file, an observation
/// never reaches the settings file, and losing the state (an emptied directory, a volume that went
/// away) costs the badges and the snapshots and not the choices: a card its operator hid stays hidden.
/// </summary>
[Trait("Scenario", "state-path")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class AppStateSplitScenarioTests(StatePathEnvironment environment) : IClassFixture<StatePathEnvironment>
{
    /// <summary>The card the scenario's own demo stack makes: a card the dashboard only ever sees.</summary>
    const string ObservedCard = "Docker:observed-stack";

    const string ProbeShortcut = "State Path Probe";
    const string ProbeShortcutCard = "Shortcut:State Path Probe";
    const string ProbeUrl = "https://example.com/state-path-probe";

    [Fact]
    public async Task A_choice_the_operator_made_is_written_to_the_settings_file_and_never_to_the_state_file()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new HttpClient { BaseAddress = environment.BaseUrl };

        // When: a shortcut is added
        using (var body = new StringContent($$"""{"name":"{{ProbeShortcut}}","url":"{{ProbeUrl}}"}""", Encoding.UTF8, "application/json"))
        using (var created = await client.PostAsync(new Uri("api/shortcuts", UriKind.Relative), body, cancellationToken))
        {
            // Then: it is accepted as the operator's own setting
            created.StatusCode.Should().Be(HttpStatusCode.OK, "because the shortcut is the operator's own setting");
        }

        try
        {
            // Then: the card it made is served
            // The app list is what makes the dashboard observe, so reading it first also proves the
            // state file exists - and the shortcut is served as a card, which is the half that works.
            (await CardKeysAsync(client, "api/apps", cancellationToken)).Should().Contain(ProbeShortcutCard);

            // Then: the settings file holds the link that was typed
            var settings = await WaitUntilAsync(
                () => ReadScenarioSettingsAsync(cancellationToken),
                text => text.Contains(ProbeShortcut, StringComparison.Ordinal),
                "until the settings file holds the shortcut",
                cancellationToken);

            settings.Should().Contain(ProbeUrl, "because a shortcut is intent, and intent belongs in the file under version control");

            // Then: the state file's baseline holds the card key
            // The baseline is a set of card keys, and it holds every kind of card on purpose: a shortcut
            // the operator just added joins it exactly as a stack that was just deployed does, because
            // that record is the only thing that can say which card appeared later.
            var state = await WaitUntilAsync(
                () => environment.ReadAppStateAsync(cancellationToken),
                text => text is not null && KnownAppsOf(text).Contains(ProbeShortcutCard),
                "the state file naming the new card's key",
                cancellationToken);

            state.Should().NotBeNull("because the dashboard has observed its apps by now");

            KnownAppsOf(state!).Should().Contain(ProbeShortcutCard,
                "because the baseline is what makes a card that appeared later look new, whatever brought it");

            // Then: what the state file learned about the card is only that it was seen
            // What the state file learned about this card is only that it was seen. The link itself - the
            // name and the url the operator typed - is intent, and intent never comes here.
            state.Should().NotContain(ProbeUrl,
                "because the state file records what the dashboard saw, and it saw nothing here");

            // Then: and the new badge is the only thing it recorded
            NewFlaggedKeysOf(state!).Should().Contain(ProbeShortcutCard,
                "because a card that appeared after the baseline is tagged until it is used, and that flag is the only thing observed about it");
        }
        finally
        {
            using var deleted = await client.DeleteAsync(
                new Uri($"api/shortcuts?name={Uri.EscapeDataString(ProbeShortcut)}", UriKind.Relative), cancellationToken);
            deleted.StatusCode.Should().Be(HttpStatusCode.NoContent, "because the fixture is left as it was found");
        }
    }

    [Fact]
    public async Task A_card_the_dashboard_detected_is_recorded_in_the_state_file_and_not_in_the_settings_file()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new HttpClient { BaseAddress = environment.BaseUrl };

        // When: the app list is read
        // The stack is part of the scenario, so the only thing that can put its key anywhere is the
        // dashboard's own observation of it.
        (await CardKeysAsync(client, "api/apps", cancellationToken)).Should().Contain(ObservedCard);

        // Then: the state file records the detected card's key
        var state = await WaitUntilAsync(
            () => environment.ReadAppStateAsync(cancellationToken),
            text => text is not null && text.Contains($"\"{ObservedCard}\"", StringComparison.Ordinal),
            "until the state file records the card",
            cancellationToken);

        KnownAppsOf(state!).Should().Contain(ObservedCard,
            "because the baseline is what separates a card that was already there from one that appeared later");

        // Then: nothing about that card reaches the settings file
        // Nothing the operator chose is involved in a card merely existing, so the settings file stays
        // out of it: no entry for the card, no name, no url, no badge.
        var settings = await ReadScenarioSettingsAsync(cancellationToken);

        settings.Should().NotContain(ObservedCard,
                "because a detected card needs no settings entry, and a 'new' badge is an observation, not a preference");
    }

    [Fact]
    public async Task Losing_the_state_file_keeps_every_choice_and_loses_only_the_observation()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new HttpClient { BaseAddress = environment.BaseUrl };

        // When: the card is hidden
        using (var body = new StringContent("""{"hidden":true}""", Encoding.UTF8, "application/json"))
        using (var hidden = await client.PutAsync(
                new Uri($"api/apps/visibility?app={Uri.EscapeDataString(ObservedCard)}", UriKind.Relative), body, cancellationToken))
        {
            // Then: the request is accepted
            hidden.StatusCode.Should().Be(HttpStatusCode.NoContent, "because hiding a card is one of the operator's settings");
        }

        try
        {
            // Then: the card is listed among the hidden ones and its entry is in the settings file
            // The hidden card is served where hidden cards are served, and its entry is in the
            // settings file - that is the record the hide wrote.
            await WaitUntilAsync(
                () => CardKeysAsync(client, "api/apps/hidden", cancellationToken),
                keys => keys.Contains(ObservedCard),
                "until the card is listed among the hidden apps",
                cancellationToken);

            (await ReadScenarioSettingsAsync(cancellationToken))
                .Should().Contain(ObservedCard, "because the hidden flag is a setting, so it lives in the settings file");

            // When: the state file is deleted
            // Now lose what the dashboard observed - an emptied state directory, a volume that went
            // away, a state file a person deleted.
            await environment.DeleteAppStateAsync(cancellationToken);

            // Then: the dashboard still answers and the choice still stands
            // The dashboard keeps answering, and the choice still stands: the card is not back in the
            // visible list, and it is still hidden.
            var visible = await CardKeysAsync(client, "api/apps", cancellationToken);

            visible.Should().NotContain(ObservedCard,
                "because hiding a card is not part of the observation, so losing the state cannot undo it");

            (await CardKeysAsync(client, "api/apps/hidden", cancellationToken))
                .Should().Contain(ObservedCard, "because the hidden flag survived with the settings that hold it");

            // Then: the observation comes back as a fresh baseline
            // What came back is only the observation, rewritten from scratch: the baseline of the cards
            // in front of it, and no per-card record for the hidden one.
            var state = await WaitUntilAsync(
                () => environment.ReadAppStateAsync(cancellationToken),
                text => text is not null && text.Contains(ObservedCard, StringComparison.Ordinal),
                "until the dashboard has written its state again",
                cancellationToken);

            KnownAppsOf(state!).Should().Contain(ObservedCard,
                "because observing the cards again is exactly what a fresh baseline is");

            // Then: and no per-card record comes back for the hidden card
            HasNoCardEntries(state!).Should().BeTrue(
                "because a hidden card carries no observed state, and the state file holds nothing else");
        }
        finally
        {
            using var body = new StringContent("""{"hidden":false}""", Encoding.UTF8, "application/json");
            using var shown = await client.PutAsync(
                new Uri($"api/apps/visibility?app={Uri.EscapeDataString(ObservedCard)}", UriKind.Relative), body, cancellationToken);
            shown.StatusCode.Should().Be(HttpStatusCode.NoContent, "because the fixture is left as it was found");
        }
    }

    /// <summary>The card keys the given app-list endpoint serves.</summary>
    static async Task<List<string>> CardKeysAsync(HttpClient client, string path, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), cancellationToken);
        response.EnsureSuccessStatusCode();

        var cards = JsonElement.Parse(await response.Content.ReadAsStringAsync(cancellationToken));

        return [.. cards.EnumerateArray().Select(card => card.GetProperty("key").GetString() ?? string.Empty)];
    }

    /// <summary>The 'KnownApps' baseline of a state file - the card keys the dashboard has seen.</summary>
    static List<string> KnownAppsOf(string state) =>
        TryGetMember(JsonElement.Parse(state), "KnownApps", out var knownApps)
            ? [.. knownApps.EnumerateArray().Select(entry => entry.GetString() ?? string.Empty)]
            : [];

    /// <summary>Whether the state file records no per-card observations.</summary>
    static bool HasNoCardEntries(string state) =>
        !TryGetMember(JsonElement.Parse(state), "Apps", out var cards) || cards.GetArrayLength() == 0;

    /// <summary>
    /// The card keys whose per-card record says <c>New</c> - the cards that appeared after the baseline
    /// and have not been used since.
    /// </summary>
    static List<string> NewFlaggedKeysOf(string state) =>
        TryGetMember(JsonElement.Parse(state), "Apps", out var cards)
            ? [.. cards.EnumerateArray()
                .Where(entry => TryGetMember(entry, "New", out var flag) && flag.ValueKind == JsonValueKind.True)
                .Select(entry => TryGetMember(entry, "Key", out var key) ? key.GetString() ?? string.Empty : string.Empty)]
            : [];

    /// <summary>
    /// Reads an object member ignoring case. These tests read the record the dashboard wrote for itself,
    /// and what they depend on is which member holds the baseline - not the casing the writer happened
    /// to choose for it.
    /// </summary>
    static bool TryGetMember(JsonElement element, string member, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, member, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    Task<string> ReadScenarioSettingsAsync(CancellationToken cancellationToken) =>
        environment.ReadSettingsAsync(cancellationToken);

    /// <summary>
    /// Polls <paramref name="read"/> until <paramref name="isDone"/> accepts what it returned, and
    /// answers that value. Every one of these waits is for a file the dashboard writes on its own
    /// schedule, so waiting is the only correct thing a test can do with it.
    /// </summary>
    static async Task<T> WaitUntilAsync<T>(
        Func<Task<T>> read,
        Func<T, bool> isDone,
        string description,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(AppsPage.StateChangeTimeoutMs / 1000);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var value = await read();

            if (isDone(value))
                return value;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"The scenario never got {description}.");

            await Task.Delay(500, cancellationToken);
        }
    }
}
