using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// End-to-end coverage for cards that share a title: two cards may be called the same thing
/// (a shortcut named like a compose stack, the same workload in two namespaces), and the only
/// thing that identifies either one is its card key. These tests hold that boundary: the list
/// keeps both cards, the settings stay on the card they were written for, the grid says which
/// card is which, and an API call that addresses a card by a bare name is refused with the
/// grammar rather than guessing a card or answering 500.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class DuplicateCardScenarioTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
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

    /// <summary>The stack the basic scenario always runs, used here as the other half of the duplicate.</summary>
    const string StackName = "web-stack";

    const string StackKey = "Docker:web-stack";

    [Fact]
    public async Task A_shortcut_named_like_a_stack_stays_a_second_card_with_its_own_key()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // When: a shortcut is added with the name a stack already has
        await CreateShortcutAsync(client, StackName, "https://example.com/two-cards", cancellationToken);

        try
        {
            // Then: the list keeps both cards, each under its own key
            var root = await client.GetAppsAsync(cancellationToken);

            var stack = FindCard(root, StackKey);
            var shortcut = FindCard(root, $"Shortcut:{StackName}");

            stack.GetProperty("source").GetString().Should().Be("docker", "because one card is the stack itself");
            shortcut.GetProperty("source").GetString().Should().Be("shortcut", "because the other is the user's shortcut");
            shortcut.GetProperty("url").GetString().Should().Be("https://example.com/two-cards", "because the shortcut keeps its own target");

            // Then: both carry the same name, and only their keys tell them apart
            // Both cards are addressed through the key, and only through it. 'name' stays what the
            // runtime or the user calls the card - here the same string for both, which is exactly
            // why it cannot be the identity.
            stack.GetProperty("name").GetString().Should().Be(StackName, "because 'name' is the stack's runtime name, not its identity");
            shortcut.GetProperty("name").GetString().Should().Be(StackName, "because the shortcut's name is what it shows, not what identifies it");
        }
        finally
        {
            await DeleteShortcutAsync(client, StackName, cancellationToken);
        }
    }

    [Fact]
    public async Task Writing_a_card_setting_for_one_of_two_same_titled_cards_leaves_the_other_alone()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        await CreateShortcutAsync(client, StackName, "https://example.com/two-cards", cancellationToken);

        try
        {
            const string renamed = "Stack Card Title";

            // When: one of the two cards is retitled through its key
            using var response = await client.SetAppSettingsAsync(StackKey,
                """{"displayName":"Stack Card Title"}""", cancellationToken);
            response.StatusCode.Should().Be(HttpStatusCode.NoContent, "because the stack card is addressed by its key");

            await WaitUntilCardTitleAsync(client, StackKey, renamed, cancellationToken);

            var root = await client.GetAppsAsync(cancellationToken);

            // Then: only the card that was named changed
            FindCard(root, StackKey).GetProperty("displayName").GetString().Should().Be(renamed,
                "because the setting was written for the stack card");
            FindCard(root, $"Shortcut:{StackName}").GetProperty("displayName").GetString().Should().Be(StackName,
                "because the shortcut shares only the title, so it keeps its own");

            // When: the other card is retitled through its own key
            // A shortcut is a card like any other, so its title is a per-card setting too: the
            // endpoint takes its key, and the shortcut record (the link a person typed) is untouched.
            using var shortcutSettings = await client.SetAppSettingsAsync(
                $"Shortcut:{StackName}",
                """{"displayName":"Shortcut Card Title"}""", cancellationToken);
            shortcutSettings.StatusCode.Should().Be(HttpStatusCode.NoContent,
                "because naming a card is one setting whatever made the card");

            // Then: each card keeps the title that was written for it
            var retitledRoot = await client.GetAppsAsync(cancellationToken);

            FindCard(retitledRoot, $"Shortcut:{StackName}").GetProperty("displayName").GetString()
                .Should().Be("Shortcut Card Title", "because the second card was named through its own key");
            FindCard(retitledRoot, StackKey).GetProperty("displayName").GetString().Should().Be(renamed,
                "because the two cards stay separate settings even though they share a title");
        }
        finally
        {
            using var clearStack = await client.SetAppSettingsAsync(StackKey, """{"displayName":""}""", cancellationToken);
            using var clearShortcut = await client.SetAppSettingsAsync($"Shortcut:{StackName}", """{"displayName":""}""", cancellationToken);
            await DeleteShortcutAsync(client, StackName, cancellationToken);
        }
    }

    [Fact]
    public async Task The_grid_labels_two_same_titled_cards_by_their_keys()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        await CreateShortcutAsync(client, StackName, "https://example.com/two-cards", cancellationToken);

        try
        {
            await using var context = await browser.NewContextAsync(environment);
            var apps = new AppsPage(await context.NewPageAsync());
            await apps.LoadAsync(environment.BaseUrl);

            // Then: the grid shows both cards, each labelled with the key that tells it apart
            // Two cards with one title: the grid shows both, and each carries the key that
            // distinguishes it. A card whose title is unique gets no second label.
            await apps.WaitForCardTitlesAsync(StackName, 2);

            var subtitles = await apps.CardKeyLabelsAsync();
            subtitles.Should().Contain(StackKey, "because the stack card says which one it is")
                .And.Contain($"Shortcut:{StackName}", "because the shortcut card says the same");
            subtitles.Should().NotContain("Docker:solo-stack",
                "because a card whose title is unique needs no label to tell it apart");

            (await apps.CardKeyTextAsync(StackKey))
                .Should().Contain("docker", "because the subtitle a person reads spells the source")
                .And.Contain(StackName, "and the stack it belongs to");

            (await apps.CardByKey($"Shortcut:{StackName}").IsVisibleAsync())
                .Should().BeTrue("because a duplicated title can still be addressed unambiguously");
        }
        finally
        {
            await DeleteShortcutAsync(client, StackName, cancellationToken);
        }
    }

    [Fact]
    public async Task An_app_value_that_is_a_bare_name_is_refused_with_the_key_grammar()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // When: a card verb is asked with a bare name
        // A bare name where a card key belongs: this is the ordinary call a person's 'Stop' makes,
        // made with the wrong identity, which is what the guard refuses rather than guessing a card.
        using var response = await client.StopAppAsync(StackName, cancellationToken);

        // Then: the refusal answers with the key grammar rather than guessing a card
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest,
            "because an app name is not a card key, and guessing which card was meant is how cards got mixed up");
        (await response.Content.ReadAsStringAsync(cancellationToken))
            .Should().Contain(StackName, "because the message repeats the value that was rejected")
            .And.Contain("Docker:<project>", "because the answer shows the key shape to use instead");
    }

    static async Task CreateShortcutAsync(ScenarioApiClient client, string name, string url, CancellationToken cancellationToken)
    {
        using var response = await client.CreateShortcutAsync($$"""{"name":"{{name}}","url":"{{url}}"}""", cancellationToken);

        // A previous run that was interrupted may have left the shortcut behind.
        response.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Conflict);
    }

    static async Task DeleteShortcutAsync(ScenarioApiClient client, string name, CancellationToken cancellationToken)
    {
        using var response = await client.DeleteShortcutAsync(name, cancellationToken);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.NoContent, HttpStatusCode.NotFound);
    }

    static async Task WaitUntilCardTitleAsync(ScenarioApiClient client, string cardKey, string title, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (true)
        {
            var apps = await client.GetAppsAsync(cancellationToken);

            if (string.Equals(FindCard(apps, cardKey).GetProperty("displayName").GetString(),
                    title, StringComparison.Ordinal))
                return;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"The card '{cardKey}' never showed the title '{title}'.");

            await Task.Delay(250, cancellationToken);
        }
    }

    /// <summary>The one card list entry with this card key; the key is what the API addresses cards by.</summary>
    static JsonElement FindCard(JsonElement apps, string key)
    {
        foreach (var card in apps.EnumerateArray())
        {
            if (string.Equals(card.GetProperty("key").GetString(), key, StringComparison.Ordinal))
                return card;
        }

        throw new TimeoutException($"The card '{key}' was not in the app list.");
    }
}
