using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using System.Text.Json;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// The shortcut endpoints asked directly, with no browser between the request and the answer.
/// </summary>
/// <remarks>
/// <para>
/// A browser never reaches most of these guards: the shortcut dialog refuses an empty name and a
/// scheme-less url before it sends either, so what the API answers a client it did not design - a script,
/// a health monitor, an agent tool - is asserted nowhere today. That answer is a contract: a status, a
/// <c>problem+json</c> document whose <c>detail</c> is the sentence a person would be shown, and no write
/// at all. The second half is the half a status code alone does not prove, so every case here reads the
/// shortcut list and the scenario's settings file afterwards.
/// </para>
/// <para>
/// The last case is the one about the urls themselves. A shortcut's name goes into a query value, which is
/// what lets a name carry a <c>/</c>, a <c>#</c> or a space at all: a name sent as a *path* segment is
/// decoded by Kestrel before routing, where <c>%2F</c> becomes a separator and the name no longer matches
/// its own route. This test is that fact rather than the suspicion of it.
/// </para>
/// </remarks>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class ShortcutsApiTests(BasicEnvironment environment) : IAsyncLifetime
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

    const string WorkingUrl = "https://example.com";

    [Theory]
    [InlineData("""{ "url": "https://example.com" }""")]
    [InlineData("""{ "name": "", "url": "https://example.com" }""")]
    [InlineData("""{ "name": "   ", "url": "https://example.com" }""")]
    public async Task A_shortcut_without_a_name_is_answered_in_words_a_client_can_show(string body)
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        var storedBefore = ShortcutNames(await client.GetShortcutsAsync(cancellationToken));
        var fileBefore = await ShortcutsInSettingsAsync(cancellationToken);

        // When
        using var response = await client.CreateShortcutAsync(body, cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: the refusal is a problem document, and its detail is the sentence a client shows
        problem.Status.Should().Be(400, "because a link without a name is not a link");
        problem.ContentType.Should().Be("application/problem+json", "because the API answers every error as a problem document");
        problem.DocumentStatus.Should().Be(400, "because the document repeats the transport status, so a proxy cannot hide which one failed");
        problem.Type.Should().Be("https://tools.ietf.org/html/rfc9110#section-15.5.1", "because a bad request says so by its type");
        problem.Detail.Should().Be("The shortcut name is required.", "because the detail is the sentence a client shows its user");
        problem.Instance.Should().Be("/api/shortcuts", "because the document names the endpoint that refused it");

        // Then: a refused create wrote nothing - not to the list, not to the file that stores it
        ShortcutNames(await client.GetShortcutsAsync(cancellationToken)).Should().Equal(storedBefore,
            "because a link that was refused is not a link anyone can act on");
        (await ShortcutsInSettingsAsync(cancellationToken)).Should().Equal(fileBefore,
            "because a request that was refused never reached the settings file");
    }

    /// <summary>
    /// The url guard, on the verb the UI really does reach it on. The dialog validates a url when creating a
    /// shortcut and lets any url through when editing one, so a scheme-less value typed into the edit form is
    /// a request - and <c>ShortcutService.ValidateUrl</c> is the only thing between it and the file.
    /// </summary>
    [Theory]
    [InlineData("example.com/x")]
    [InlineData("dfdfdf")]
    [InlineData("://x")]
#pragma warning disable CA1054 // The url is the text sent in a request body, including the values that are not urls - that is the point of the case.
    public async Task Editing_a_shortcut_to_a_relative_url_keeps_the_link_exactly_as_it_was(string url)
#pragma warning restore CA1054
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);
        const string name = "E2E Api Url";

        await CreateShortcutAsync(client, name, WorkingUrl, cancellationToken);

        try
        {
            // When
            using var response = await client.UpdateShortcutAsync(
                name, $$"""{ "name": "{{name}}", "url": "{{url}}" }""", cancellationToken);
            var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

            // Then: the edit is refused, in words that say what a url is
            problem.Status.Should().Be(400);
            problem.ContentType.Should().Be("application/problem+json");
            problem.Detail.Should().Be(
                "The shortcut url must be an absolute URL, e.g. https://example.com.",
                "because the answer names what a valid url looks like, not just that this one is not");

            // Then: the record is untouched - the url still works and the icon is still unset
            var kept = ShortcutRecord(await client.GetShortcutsAsync(cancellationToken), name);
            kept.GetProperty("url").GetString().Should().Be(WorkingUrl,
                "because a url that was refused did not replace the one that works");
            kept.GetProperty("icon").ValueKind.Should().Be(JsonValueKind.Null,
                "because the rest of the record was not written either");
        }
        finally
        {
            await DeleteShortcutAsync(client, name, cancellationToken);
        }
    }

    [Theory]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task A_shortcut_that_was_never_made_says_so_rather_than_failing(string verb)
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);
        const string missing = "E2E Api Never Made";

        // When
        using var response = verb == "PUT"
            ? await client.UpdateShortcutAsync(missing, $$"""{ "name": "{{missing}}", "url": "{{WorkingUrl}}" }""", cancellationToken)
            : await client.DeleteShortcutAsync(missing, cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: the answer is a 404 that names the link it could not find
        problem.Status.Should().Be(404, "because there is no such link to change or remove");
        problem.ContentType.Should().Be("application/problem+json");
        problem.Type.Should().Be("https://tools.ietf.org/html/rfc9110#section-15.5.5");
        problem.Detail.Should().Be($"The shortcut '{missing}' was not found.",
            "because the name that was asked for is the thing the caller needs to see");

        // Then: the failed request created nothing
        ShortcutNames(await client.GetShortcutsAsync(cancellationToken)).Should().NotContain(missing,
            "because a request for a link that does not exist did not create one");
    }

    /// <summary>
    /// Every awkward name a shortcut can have, all the way round: created, listed as a card, renamed, listed
    /// again, deleted. A shortcut's card key is its name (<c>Shortcut:&lt;name&gt;</c>), so this is also the
    /// claim that a card key containing <c>/</c>, <c>#</c> or <c>:</c> survives being sent back as the
    /// <c>?app=</c> value the app verbs are addressed by - which is the whole reason card keys are query
    /// values and never path segments.
    /// </summary>
    [Theory]
    [InlineData("a/b")]
    [InlineData("a#b")]
    [InlineData("a:b")]
    [InlineData("a b")]
    public async Task A_name_the_url_syntax_cannot_carry_still_round_trips(string name)
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);
        var renamed = $"{name} renamed";

        try
        {
            // When: a shortcut is created with that name
            await CreateShortcutAsync(client, name, WorkingUrl, cancellationToken);

            // Then: the name is stored as it was sent, and its card is addressed by the key it makes
            ShortcutNames(await client.GetShortcutsAsync(cancellationToken)).Should().Contain(name,
                "because the name that was sent is the name that was stored");
            CardKeys(await client.GetAppsAsync(cancellationToken)).Should().Contain($"Shortcut:{name}",
                "because the card it became is addressable by the key its name makes");

            // When: the same shortcut is renamed
            using var updated = await client.UpdateShortcutAsync(
                name, $$"""{ "name": "{{renamed}}", "url": "{{WorkingUrl}}" }""", cancellationToken);
            updated.EnsureSuccessStatusCode();

            // Then: the link and its card both move to the new name - one link, not two
            ShortcutNames(await client.GetShortcutsAsync(cancellationToken)).Should().Contain(renamed)
                .And.NotContain(name, "because a rename moves the link, it does not copy it");
            CardKeys(await client.GetAppsAsync(cancellationToken)).Should().Contain($"Shortcut:{renamed}",
                "because the card follows the name it is keyed by");
        }
        finally
        {
            await DeleteShortcutAsync(client, renamed, cancellationToken);
            await DeleteShortcutAsync(client, name, cancellationToken);
        }

        // Then: a name that needs escaping is a name that can be deleted again
        ShortcutNames(await client.GetShortcutsAsync(cancellationToken)).Should().NotContain([name, renamed],
            "because a name that needs escaping is still a name that can be deleted");
    }

    // ---------------------------------------------------------------- helpers

    static async Task CreateShortcutAsync(ScenarioApiClient client, string name, string url, CancellationToken cancellationToken)
    {
        using var response = await client.CreateShortcutAsync(
            $$"""{ "name": "{{name}}", "url": "{{url}}" }""", cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Cleanup, not a claim: a case that failed before its rename has no renamed link to delete, and a
    /// cleanup failure here would hide the assertion that actually broke.
    /// </summary>
    static async Task DeleteShortcutAsync(ScenarioApiClient client, string name, CancellationToken cancellationToken)
    {
        using var response = await client.DeleteShortcutAsync(name, cancellationToken);
    }

    static JsonElement ShortcutRecord(JsonElement shortcuts, string name) =>
        shortcuts.EnumerateArray().Single(shortcut => string.Equals(shortcut.GetProperty("name").GetString(), name, StringComparison.Ordinal));

    static string[] ShortcutNames(JsonElement shortcuts) =>
        [.. shortcuts.EnumerateArray().Select(shortcut => shortcut.GetProperty("name").GetString() ?? string.Empty)];

    static string[] CardKeys(JsonElement apps) =>
        [.. apps.EnumerateArray().Select(app => app.GetProperty("key").GetString() ?? string.Empty)];

    /// <summary>The links the scenario's settings file carries - the store these endpoints write.</summary>
    async Task<string[]> ShortcutsInSettingsAsync(CancellationToken cancellationToken)
    {
        using var document = await environment.ReadSettingsDocumentAsync(cancellationToken);

        return [.. ScenarioSettingsJson.Records(document.RootElement, "Shortcuts")
            .Select(entry => entry.GetProperty("Name").GetString() ?? string.Empty)];
    }
}
