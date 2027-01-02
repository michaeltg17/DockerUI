using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using System.Net;
using System.Text.Json;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// The card verbs asked directly: what a client that is not this dashboard's own UI is answered when it
/// asks for something that cannot be done, and what the dashboard did not do in answer to that request.
/// </summary>
/// <remarks>
/// <para>
/// Every case here is a guard the browser either cannot reach or only describes through its own copy: a
/// card key that names no card, a card key that is not a card key, a split that no compose file would
/// make, a body that is not JSON. The API is the same API for a script or an agent tool, so its answers
/// are pinned at the wire - status, <c>problem+json</c> shape, and the sentence in <c>detail</c>.
/// </para>
/// <para>
/// The claim that costs the most to leave unproved is the negative one: a refused request wrote nothing.
/// These verbs all end in a write to the settings file, so each case reads that file back and compares it
/// with what it held before the request.
/// </para>
/// </remarks>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class AppsApiTests(BasicEnvironment environment) : IAsyncLifetime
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

    const string StackKey = "Docker:web-stack";
    const string MissingKey = "Docker:no-such-app-anywhere";

    /// <summary>A card that exists in this scenario but is not a compose stack: no project to split.</summary>
    const string StandaloneKey = "Docker:Container:e2e-standalone";

    [Theory]
    [InlineData("start")]
    [InlineData("stop")]
    [InlineData("restart")]
    [InlineData("seen")]
    [InlineData("visibility")]
    [InlineData("settings")]
    [InlineData("join")]
    public async Task Every_card_verb_answers_the_same_404_for_a_key_that_names_no_card(string verb)
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);
        var cardsBefore = CardKeys(await client.GetAppsAsync(cancellationToken));

        // When: each card verb is asked with a key that names no card
        using var response = await AskAsync(client, verb, MissingKey, cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: every verb answers the same 404, naming the key it could not find
        problem.Status.Should().Be(404, $"because {verb} has nothing to act on");
        problem.ContentType.Should().Be("application/problem+json", "because the same document shape answers every verb");
        problem.Type.Should().Be("https://tools.ietf.org/html/rfc9110#section-15.5.5");
        problem.Detail.Should().Be($"The app '{MissingKey}' was not found.",
            "because the key that was asked for is what the caller needs to correct");
        problem.Instance.Should().Be($"/api/apps/{verb}", "because the document names the endpoint that refused it");

        // Then: and nothing about the card list changed
        CardKeys(await client.GetAppsAsync(cancellationToken)).Should().Equal(cardsBefore,
            "because asking for a card that does not exist did not make one, hide one or move one");
    }

    /// <summary>
    /// A card key that cannot name a card is refused before any lookup runs, and the answer says why. The
    /// unqualified case is the one a client written against the older routes sends: this build addresses
    /// cards by key, so 'web-stack' gets the grammar back rather than a bare 404.
    /// </summary>
    [Theory]
    [InlineData("", null)]
    [InlineData("..", "Invalid app '..'.")]
    [InlineData("web-stack", "is an app name, not a card key")]
    [InlineData("Docker:a:b:c", "Invalid card key")]
    [InlineData("Docker:Container:a:b", "Invalid card key")]
    [InlineData("Kubernetes:default:Deployment:", "Invalid card key")]
    [InlineData("Lan:192.168.1.5:not-a-port", "Invalid card key")]
    public async Task A_value_that_cannot_be_a_card_key_is_refused_with_the_grammar(string appValue, string? expectedDetail)
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // When: the stop verb is asked with that value
        using var response = await client.StopAppAsync(appValue, cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: it is refused as a key that cannot exist, before any lookup
        problem.Status.Should().Be(400);
        problem.ContentType.Should().Be("application/problem+json");

        if (expectedDetail is not null)
            problem.Detail.Should().Contain(expectedDetail);

        if (appValue == "web-stack")
            problem.Detail.Should().Contain("Docker:<project>",
                "because the answer that teaches the grammar is what makes a wrong client right next time");
    }

    /// <summary>
    /// Splitting is a compose concept. A card with no compose project has no services to split out, and the
    /// answer says what is wrong with the card rather than pretending the service name was the problem.
    /// </summary>
    [Fact]
    public async Task Splitting_a_card_that_is_not_a_compose_stack_is_refused_as_such()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);
        var splitsBefore = await SplitsInSettingsAsync(cancellationToken);

        // When: that card is asked to be split
        using var response = await client.SplitAppAsync(StandaloneKey, """{ "services": ["anything"] }""", cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: the refusal says the card itself cannot be split
        problem.Status.Should().Be(409, "because the card itself cannot be split, whatever is asked of it");
        problem.ContentType.Should().Be("application/problem+json");
        problem.Detail.Should().Be($"The app '{StandaloneKey}' is not a compose stack and cannot be split.");

        // Then: and the settings file is as it was
        (await SplitsInSettingsAsync(cancellationToken)).Should().Equal(splitsBefore,
            "because a split that was refused left the settings file as it found it");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "services": [] }""")]
    public async Task Splitting_nothing_out_of_a_stack_is_refused(string body)
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);
        var splitsBefore = await SplitsInSettingsAsync(cancellationToken);

        // When: a split with no services in it is asked for
        using var response = await client.SplitAppAsync(StackKey, body, cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: the refusal says the service list is empty
        problem.Status.Should().Be(400);
        problem.Detail.Should().Be("The 'services' list must not be empty.",
            "because a split with no services in it is a request that asks for nothing");

        // Then: and the settings file is as it was
        (await SplitsInSettingsAsync(cancellationToken)).Should().Equal(splitsBefore);
    }

    [Theory]
    [InlineData("""{ "services": [""] }""", 400, "Service names must not be empty.")]
    [InlineData("""{ "services": ["  "] }""", 400, "Service names must not be empty.")]
    [InlineData("""{ "services": ["no-such-service"] }""", 404, "The service 'no-such-service' was not found in the stack 'web-stack'.")]
    public async Task Splitting_a_service_the_stack_does_not_have_says_which_part_was_wrong(string body, int expectedStatus, string expectedDetail)
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);
        var splitsBefore = await SplitsInSettingsAsync(cancellationToken);

        // When: that split is asked for
        using var response = await client.SplitAppAsync(StackKey, body, cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: the answer names which part of the request was wrong
        problem.Status.Should().Be(expectedStatus,
            "because a name that is empty is a bad request and a name the stack does not have is a missing one");
        problem.ContentType.Should().Be("application/problem+json");
        problem.Detail.Should().Be(expectedDetail);

        // Then: and no part of it was written
        (await SplitsInSettingsAsync(cancellationToken)).Should().Equal(splitsBefore,
            "because half of a split was not written either");
    }

    [Fact]
    public async Task Splitting_a_service_that_is_already_split_says_so_instead_of_writing_it_twice()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        using var first = await client.SplitAppAsync(StackKey, """{ "services": ["nginx"] }""", cancellationToken);
        first.EnsureSuccessStatusCode();

        try
        {
            var splitsAfterFirst = await SplitsInSettingsAsync(cancellationToken);

            // When: the same service is split out again
            using var again = await client.SplitAppAsync(StackKey, """{ "services": ["nginx"] }""", cancellationToken);
            var problem = await ScenarioApiClient.ReadProblemAsync(again, cancellationToken);

            // Then: the answer says it is already its own card
            problem.Status.Should().Be(409, "because the service is already its own card");
            problem.ContentType.Should().Be("application/problem+json");
            problem.Detail.Should().Be("The service 'nginx' is already split out of the stack 'web-stack'.");

            // Then: and the file still lists it once
            (await SplitsInSettingsAsync(cancellationToken)).Should().Equal(splitsAfterFirst,
                "because a repeated split did not list the service twice");
        }
        finally
        {
            await JoinQuietlyAsync(client, "nginx", cancellationToken);
        }
    }

    [Theory]
    [InlineData(StackKey, "The app 'Docker:web-stack' is not a split part and cannot be joined.")]
    [InlineData(StandaloneKey, "The app 'Docker:Container:e2e-standalone' is not a split part and cannot be joined.")]
    public async Task Joining_a_card_that_is_not_a_split_part_names_the_card_it_was_asked_to_join(string cardKey, string expectedDetail)
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);
        var splitsBefore = await SplitsInSettingsAsync(cancellationToken);

        // When: that card is asked to be joined
        using var response = await client.JoinAppAsync(cardKey, cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: the refusal names the card that is already whole
        problem.Status.Should().Be(409, "because the card is whole, so there is nothing to bring back");
        problem.ContentType.Should().Be("application/problem+json");
        problem.Detail.Should().Be(expectedDetail);

        // Then: and no split of anything changed
        (await SplitsInSettingsAsync(cancellationToken)).Should().Equal(splitsBefore,
            "because a join that made no sense changed no split of anything");
    }

    /// <summary>
    /// A body that is not JSON never reaches a guard of the app's own: the reader refuses it, and the answer
    /// carries both what the endpoint expected and what the JSON reader made of it. This is the answer a
    /// hand-written script gets most often, so it is worth pinning exactly.
    /// </summary>
    [Theory]
    [InlineData("""{ "name": """)]
    [InlineData("not json at all")]
    public async Task A_body_that_is_not_JSON_is_answered_with_what_the_reader_made_of_it(string body)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        // Given
        using var client = new ScenarioApiClient(environment);
        var entryBefore = await AppEntryInSettingsAsync(StackKey, cancellationToken);

        // When: that body is sent to a card's settings verb
        using var response = await client.SetAppSettingsAsync(StackKey, body, cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: the answer says the body is the problem and why the reader refused it
        problem.Status.Should().Be(400);
        problem.ContentType.Should().Be("application/problem+json");
        problem.Detail.Should().NotBeNullOrWhiteSpace("because the reason the body could not be read is the answer");
        problem.Detail.Should().Contain("request body as JSON",
            "because the answer says the body is the problem, not the card it was addressed to");
        problem.Detail.Should().Contain("BytePositionInLine",
            "because the JSON reader's own reason is joined in, which is what turns 'bad request' into a fixable line");

        // Then: and the card's entry in the file is unchanged
        (await AppEntryInSettingsAsync(StackKey, cancellationToken)).Should().Be(entryBefore,
            "because a body nobody could read changed nothing about the card");
    }

    /// <summary>
    /// A card's url override is the link every client opens - the browser, another tab, an agent - so the
    /// API holds it to the same grammar a shortcut's url is held to. The dashboard's own dialog prefixes
    /// what a person types with https, so nothing in this UI can produce these bodies; they are what a
    /// script or a hand-written request sends, and the sentence that refuses them is one sentence for both
    /// verbs, with only the subject differing. <c>://x</c> is the interesting case: the UI's rule counts
    /// <c>://</c> as an explicit scheme and prefixes it, and this is where the value is refused.
    /// </summary>
    [Theory]
    [InlineData("not a url")]
    [InlineData("example.com/x")]
    [InlineData("://x")]
    [InlineData("   dfdfdf   ")]
#pragma warning disable CA1054 // The value is the text sent in a request body, including the values that are not urls - that is the point of the case.
    public async Task A_card_url_that_is_not_an_address_is_refused_with_the_shortcut_rule(string url)
#pragma warning restore CA1054
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);
        var entryBefore = await AppEntryInSettingsAsync(StackKey, cancellationToken);

        // When: that value is sent as a card's url
        using var response = await client.SetAppSettingsAsync(StackKey, $$"""{ "url": "{{url}}" }""", cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: the same sentence that refuses a shortcut url refuses it
        problem.Status.Should().Be(400, "because a card that opens nothing is a card the grid cannot open");
        problem.ContentType.Should().Be("application/problem+json");
        problem.Detail.Should().Be("The app url must be an absolute URL, e.g. https://example.com.",
            "because the rule is shared with shortcuts and names what was refused, not the caller's grammar");
        problem.Instance.Should().Be("/api/apps/settings");

        // Then: and nothing reached the card or its file
        (await AppEntryInSettingsAsync(StackKey, cancellationToken)).Should().Be(entryBefore,
            "because a url that was refused never reached the card or its settings file");
    }

    /// <summary>
    /// Blank is not a bad url: it is the card's operator saying 'no url override', which is the third case of
    /// the merge patch this verb speaks. Refusing it would make the dialog's own 'leave it empty' impossible
    /// to send, so the guard runs only on a value that claims to be an address.
    /// </summary>
    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    [InlineData("null")]
#pragma warning disable CA1054 // The member is the text of a JSON body: 'null', an empty string and spaces are the three cases the merge patch defines.
    public async Task A_blank_card_url_clears_the_override_instead_of_being_refused(string urlMember)
#pragma warning restore CA1054
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        using var set = await client.SetAppSettingsAsync(StackKey, """{ "url": "https://example.com/clear-me" }""", cancellationToken);
        set.EnsureSuccessStatusCode();
        (await AppEntryInSettingsAsync(StackKey, cancellationToken))
            .Should().Contain("https://example.com/clear-me", "because the override that is about to be cleared is in the file");

        // When: that blank member is sent for a card that has an override
        using var response = await client.SetAppSettingsAsync(StackKey, $$"""{ "url": {{urlMember}} }""", cancellationToken);
        // Then: clearing an override is accepted, not refused
        response.StatusCode.Should().Be(HttpStatusCode.NoContent, "because clearing an override is an answer, not a rejection");

        // Then: the Url member is gone from the file
        (await AppEntryInSettingsAsync(StackKey, cancellationToken))
            .Should().NotContain("\"Url\"", "because an empty url means the card goes back to what its runtime resolves");

        // Then: and the card reports no url override
        var card = (await client.GetAppsAsync(cancellationToken)).EnumerateArray()
            .First(app => string.Equals(app.GetProperty("key").GetString(), StackKey, StringComparison.Ordinal));
        (card.TryGetProperty("urlOverride", out var urlOverride) && urlOverride.ValueKind != JsonValueKind.Null)
            .Should().BeFalse("because the card shows what its runtime resolved, not a leftover empty string");
    }

    /// <summary>
    /// A url that is an address is stored exactly as it was sent - the text, not a re-rendered <see cref="Uri"/>.
    /// A protocol handler such as <c>obs://</c> is the case that proves it: parsing and re-writing would append a
    /// slash the handler does not accept. Surrounding spaces are the one thing that is corrected, because a
    /// stored url with spaces in it is a link that breaks somewhere else.
    /// </summary>
    [Theory]
    [InlineData("obs://startstream", "obs://startstream")]
    [InlineData("  https://example.com/padded  ", "https://example.com/padded")]
#pragma warning disable CA1054 // One of the pair is deliberately not a url as typed; the pair is the point of the case.
    public async Task A_card_url_is_stored_as_the_text_that_was_sent(string url, string expected)
#pragma warning restore CA1054
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        try
        {
            // When: that value is sent as the card's url
            using var response = await client.SetAppSettingsAsync(StackKey, $$"""{ "url": "{{url}}" }""", cancellationToken);
            response.StatusCode.Should().Be(HttpStatusCode.NoContent);

            // Then: the file holds the text that was sent
            (await AppEntryInSettingsAsync(StackKey, cancellationToken))
                .Should().Contain($$"""{{expected}}""", "because the settings file holds what a person wrote, not a parsed copy of it");

            // Then: and the card reports the same text as its override
            var card = (await client.GetAppsAsync(cancellationToken)).EnumerateArray()
                .First(app => string.Equals(app.GetProperty("key").GetString(), StackKey, StringComparison.Ordinal));
            card.GetProperty("urlOverride").GetString().Should().Be(expected,
                "because the card opens the address that was chosen, spaces and all");
        }
        finally
        {
            await ClearUrlOverrideQuietlyAsync(client, cancellationToken);
        }
    }

    // ---------------------------------------------------------------- helpers

    static Task<HttpResponseMessage> AskAsync(ScenarioApiClient client, string verb, string cardKey, CancellationToken cancellationToken) => verb switch
    {
        "start" => client.StartAppAsync(cardKey, cancellationToken),
        "stop" => client.StopAppAsync(cardKey, cancellationToken),
        "restart" => client.RestartAppAsync(cardKey, cancellationToken),
        "seen" => client.MarkAppSeenAsync(cardKey, cancellationToken),
        "visibility" => client.SetAppVisibilityAsync(cardKey, """{ "hidden": true }""", cancellationToken),
        "settings" => client.SetAppSettingsAsync(cardKey, """{ "name": "unused" }""", cancellationToken),
        "join" => client.JoinAppAsync(cardKey, cancellationToken),
        _ => throw new ArgumentOutOfRangeException(nameof(verb), verb, "not a card verb"),
    };

    /// <summary>Joining as cleanup: a case that failed before its split has nothing to join.</summary>
    static async Task JoinQuietlyAsync(ScenarioApiClient client, string service, CancellationToken cancellationToken)
    {
        using var response = await client.JoinAppAsync($"Docker:web-stack:{service}", cancellationToken);
    }

    /// <summary>Clearing the url override as cleanup: a case that failed mid-way should not leave the card pointed elsewhere.</summary>
    static async Task ClearUrlOverrideQuietlyAsync(ScenarioApiClient client, CancellationToken cancellationToken)
    {
        using var response = await client.SetAppSettingsAsync(StackKey, """{ "url": null }""", cancellationToken);
    }

    static string[] CardKeys(JsonElement apps) =>
        [.. apps.EnumerateArray().Select(app => app.GetProperty("key").GetString() ?? string.Empty)];

    /// <summary>Every split the settings file carries: one line per stack, its services, so a diff is readable.</summary>
    async Task<string[]> SplitsInSettingsAsync(CancellationToken cancellationToken)
    {
        using var document = await environment.ReadSettingsDocumentAsync(cancellationToken);

        return [.. ScenarioSettingsJson.Records(document.RootElement, "AppSplits")
            .Select(entry => $"{entry.GetProperty(ScenarioSettingsJson.KeyMember).GetString()} = " +
                string.Join(",", entry.TryGetProperty("Services", out var services)
                    ? services.EnumerateArray().Select(service => service.GetString())
                    : []))];
    }

    /// <summary>A card's settings entry as it stands in the file, or null when the card has none.</summary>
    async Task<string?> AppEntryInSettingsAsync(string cardKey, CancellationToken cancellationToken)
    {
        using var document = await environment.ReadSettingsDocumentAsync(cancellationToken);
        var entry = ScenarioSettingsJson.FindEntry(
            document.RootElement.GetProperty("DockerUI").GetProperty("Apps"),
            ScenarioSettingsJson.KeyMember,
            cardKey);

        return entry?.GetRawText();
    }
}
