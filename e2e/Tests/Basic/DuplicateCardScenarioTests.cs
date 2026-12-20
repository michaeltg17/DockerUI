using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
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
public sealed class DuplicateCardScenarioTests(BasicEnvironment environment, BrowserFixture browser) : IClassFixture<BasicEnvironment>
{
    /// <summary>The stack the basic scenario always runs, used here as the other half of the duplicate.</summary>
    const string StackName = "web-stack";

    const string StackKey = "Docker:web-stack";

    [Fact]
    public async Task A_shortcut_named_like_a_stack_stays_a_second_card_with_its_own_key()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new HttpClient();

        await CreateShortcutAsync(client, StackName, "https://example.com/two-cards", cancellationToken);

        try
        {
            using var document = await GetAppsDocumentAsync(client, cancellationToken);
            var root = document.RootElement;

            var stack = FindCard(root, StackKey);
            var shortcut = FindCard(root, $"Shortcut:{StackName}");

            stack.GetProperty("source").GetString().Should().Be("docker", "because one card is the stack itself");
            shortcut.GetProperty("source").GetString().Should().Be("shortcut", "because the other is the user's shortcut");
            shortcut.GetProperty("url").GetString().Should().Be("https://example.com/two-cards", "because the shortcut keeps its own target");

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
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new HttpClient();

        await CreateShortcutAsync(client, StackName, "https://example.com/two-cards", cancellationToken);

        try
        {
            const string renamed = "Stack Card Title";

            var response = await PutAsync(client, $"api/apps/settings?app={Uri.EscapeDataString(StackKey)}",
                """{"displayName":"Stack Card Title"}""", cancellationToken);
            response.StatusCode.Should().Be(HttpStatusCode.NoContent, "because the stack card is addressed by its key");

            await WaitUntilCardTitleAsync(client, StackKey, renamed, cancellationToken);

            using var document = await GetAppsDocumentAsync(client, cancellationToken);
            var root = document.RootElement;

            FindCard(root, StackKey).GetProperty("displayName").GetString().Should().Be(renamed,
                "because the setting was written for the stack card");
            FindCard(root, $"Shortcut:{StackName}").GetProperty("displayName").GetString().Should().Be(StackName,
                "because the shortcut shares only the title, so it keeps its own");

            // A shortcut is a card like any other, so its title is a per-card setting too: the
            // endpoint takes its key, and the shortcut record (the link a person typed) is untouched.
            var shortcutSettings = await PutAsync(client,
                $"api/apps/settings?app={Uri.EscapeDataString($"Shortcut:{StackName}")}",
                """{"displayName":"Shortcut Card Title"}""", cancellationToken);
            shortcutSettings.StatusCode.Should().Be(HttpStatusCode.NoContent,
                "because naming a card is one setting whatever made the card");

            using var retitled = await GetAppsDocumentAsync(client, cancellationToken);
            var retitledRoot = retitled.RootElement;

            FindCard(retitledRoot, $"Shortcut:{StackName}").GetProperty("displayName").GetString()
                .Should().Be("Shortcut Card Title", "because the second card was named through its own key");
            FindCard(retitledRoot, StackKey).GetProperty("displayName").GetString().Should().Be(renamed,
                "because the two cards stay separate settings even though they share a title");
        }
        finally
        {
            await PutAsync(client, $"api/apps/settings?app={Uri.EscapeDataString(StackKey)}", """{"displayName":""}""", cancellationToken);
            await PutAsync(client, $"api/apps/settings?app={Uri.EscapeDataString($"Shortcut:{StackName}")}", """{"displayName":""}""", cancellationToken);
            await DeleteShortcutAsync(client, StackName, cancellationToken);
        }
    }

    [Fact]
    public async Task The_grid_labels_two_same_titled_cards_by_their_keys()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new HttpClient();

        await CreateShortcutAsync(client, StackName, "https://example.com/two-cards", cancellationToken);

        try
        {
            await using var context = await browser.NewContextAsync(environment);
            var apps = new AppsPage(await context.NewPageAsync());
            await apps.LoadAsync(environment.BaseUrl);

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
        using var client = new HttpClient();

        using var response = await client.PostAsync(
            new Uri(environment.BaseUrl, $"api/apps/stop?app={Uri.EscapeDataString(StackName)}"), content: null, cancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest,
            "because an app name is not a card key, and guessing which card was meant is how cards got mixed up");
        (await response.Content.ReadAsStringAsync(cancellationToken))
            .Should().Contain(StackName, "because the message repeats the value that was rejected")
            .And.Contain("Docker:<project>", "because the answer shows the key shape to use instead");
    }

    async Task CreateShortcutAsync(HttpClient client, string name, string url, CancellationToken cancellationToken)
    {
        using var body = new StringContent($$"""{"name":"{{name}}","url":"{{url}}"}""", Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(new Uri(environment.BaseUrl, "api/shortcuts"), body, cancellationToken);

        // A previous run that was interrupted may have left the shortcut behind.
        response.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Conflict);
    }

    async Task DeleteShortcutAsync(HttpClient client, string name, CancellationToken cancellationToken)
    {
        using var response = await client.DeleteAsync(
            new Uri(environment.BaseUrl, $"api/shortcuts?name={Uri.EscapeDataString(name)}"), cancellationToken);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.NoContent, HttpStatusCode.NotFound);
    }

    async Task<HttpResponseMessage> PutAsync(HttpClient client, string path, string json, CancellationToken cancellationToken)
    {
        using var body = new StringContent(json, Encoding.UTF8, "application/json");
        return await client.PutAsync(new Uri(environment.BaseUrl, path), body, cancellationToken);
    }

    async Task<JsonDocument> GetAppsDocumentAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(new Uri(environment.BaseUrl, "api/apps"), cancellationToken);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
    }

    async Task WaitUntilCardTitleAsync(HttpClient client, string cardKey, string title, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (true)
        {
            using var document = await GetAppsDocumentAsync(client, cancellationToken);

            if (string.Equals(FindCard(document.RootElement, cardKey).GetProperty("displayName").GetString(),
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
