using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using System.Text.Json;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// The description a dashboard gives of its own API, asked as a document rather than read as code.
/// </summary>
/// <remarks>
/// <para>
/// A person running the dashboard reads the cards; a <em>client</em> reads this. <c>GET /api/openapi.json</c>
/// is generated from the endpoints themselves, so it cannot name a route the app does not have - but it can go
/// quiet about a route it does, and a verb the document does not describe is a verb a generated client never
/// sends. So the assertions here are about coverage, and about the two conventions a new client has to learn
/// before its first call: a card is addressed by its card key in a query value, and every call is guarded by the
/// session except the few that answer without one.
/// </para>
/// <para>
/// This scenario's dashboard asks no password, so every route answers here. That a locked dashboard keeps this
/// document closed too is asserted in the password-file scenario, next to the other closed routes.
/// </para>
/// </remarks>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class OpenApiDocumentTests(BasicEnvironment environment) : IAsyncLifetime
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

    /// <summary>
    /// The whole surface a client builds the document from: the card verbs, the operator's settings, the
    /// shortcuts a person types, the scan, the icon catalog, the dashboard's own two verbs. Listed because what
    /// is asserted is coverage in both directions - a route that works but is not described is a route nobody
    /// outside this UI will call, and a route the document describes that this build does not map is a call a
    /// client makes in vain.
    /// </summary>
    static readonly string[] DescribedOperations =
    [
        "GET /api/apps",
        "GET /api/apps/hidden",
        "POST /api/apps/start",
        "POST /api/apps/stop",
        "POST /api/apps/restart",
        "GET /api/apps/logs",
        "POST /api/apps/seen",
        "POST /api/apps/split",
        "POST /api/apps/join",
        "PUT /api/apps/order",
        "PUT /api/apps/visibility",
        "PUT /api/apps/settings",
        "GET /api/icons",
        "GET /api/icons/suggest",
        "GET /api/shortcuts",
        "POST /api/shortcuts",
        "PUT /api/shortcuts",
        "DELETE /api/shortcuts",
        "GET /api/settings",
        "GET /api/logs",
        "GET /api/lan/scan",
        "POST /api/lan/scan",
        "POST /api/lan/scan/cancel",
        "POST /api/lan/scan/add",
        "POST /api/lan/rescan",
        "GET /api/auth/me",
        "POST /api/auth/login",
        "POST /api/self/restart",
        "POST /api/self/stop",
    ];

    /// <summary>
    /// The card verbs, which share one shape: the card is named by the <c>app</c> query value, and the refusals
    /// are the same whatever made the card.
    /// </summary>
    static readonly string[] CardVerbOperations =
    [
        "POST /api/apps/start",
        "POST /api/apps/stop",
        "POST /api/apps/restart",
        "GET /api/apps/logs",
        "POST /api/apps/seen",
        "POST /api/apps/split",
        "POST /api/apps/join",
        "PUT /api/apps/visibility",
        "PUT /api/apps/settings",
        "POST /api/lan/rescan",
    ];

    /// <summary>The calls the document says are answered without a session.</summary>
    static readonly string[] AnonymousOperations =
    [
        "POST /api/auth/login",
        "GET /api/auth/me",
    ];

    [Fact]
    public async Task The_document_describes_every_route_a_client_can_call()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);
        // When: the description this build gives of its own api is fetched
        var document = await client.GetOpenApiDocumentAsync(cancellationToken);

        // Then: the document names exactly the routes a client may call, and each says what it answers
        var described = DescribedCalls(document);
        var names = described.Select(call => call.Operation).ToArray();

        names.Should().BeEquivalentTo(DescribedOperations,
            "because a client builds its calls from this document: a route it cannot read is a route it will never use, " +
            "and a route it reads that this build does not map is a call it will make in vain");

        foreach (var (operation, definition) in described)
        {
            definition.GetProperty("summary").GetString().Should()
                .NotBeNullOrWhiteSpace($"because {operation} is described by what it answers, not only by its url");

            definition.GetProperty("responses").EnumerateObject().ToArray().Should().NotBeEmpty(
                $"because {operation} has an answer a client has to be able to expect");
        }

        // Then: only the two calls whose callers cannot sign in are answered without a session
        var unguarded = names.Where(name => !HasSessionRequirement(document, name)).ToArray();
        unguarded.Should().BeEquivalentTo(AnonymousOperations,
            "because every call is closed by the same rule as the dashboard, and the exceptions are the calls whose callers cannot sign in");
    }

    [Fact]
    public async Task The_document_addresses_a_card_by_a_query_value_and_never_by_a_path_segment()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);
        // When: the same document is read
        var document = await client.GetOpenApiDocumentAsync(cancellationToken);

        // Then: no url in it is templated
        // A card key contains ':', and a shortcut name may contain '/' or '#', so no key survives being a path
        // segment - that is why the API takes keys as query values. The document is where that rule becomes
        // visible to a client, so a templated path in it is the rule being broken.
        document.GetProperty("paths").EnumerateObject().Select(path => path.Name).ToArray()
            .Should().NotContain(name => name.Contains('{', StringComparison.Ordinal),
                "because a card is named in a query value, never in a path segment");

        // Then: every card verb names the card with a required query value
        foreach (var operation in CardVerbOperations)
        {
            var parameters = Parameters(OperationDefinition(document, operation)).ToArray();

            parameters.Select(parameter => parameter.GetProperty("name").GetString()).Should().Contain("app",
                $"because {operation} is addressed by the card key");

            var app = parameters.First(parameter =>
                string.Equals(parameter.GetProperty("name").GetString(), "app", StringComparison.Ordinal));
            app.GetProperty("in").GetString().Should().Be("query", $"because a card key is a query value ({operation})");
            app.GetProperty("required").GetBoolean().Should().BeTrue(
                $"because {operation} with no card named is not a call with an empty answer, it is a call that was not made");
        }
    }

    [Fact]
    public async Task The_document_names_what_a_suggestion_is_asked_about()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);
        // When: the same document is read
        var document = await client.GetOpenApiDocumentAsync(cancellationToken);

        // Then: a suggestion is asked about a card title or a container image, by those two names
        // This is the one operation whose input is read out of the request by hand, so nothing in the routing
        // makes the document agree with it. The names have to match the endpoint's own constants, and they have
        // to say which of the two things a caller is holding: on an icons route a bare 'name' or 'image' reads as
        // the icon's own picture, which is not what either parameter carries.
        var parameters = Parameters(OperationDefinition(document, "GET /api/icons/suggest")).ToArray();

        var names = parameters.Select(parameter => parameter.GetProperty("name").GetString()).ToArray();
        names.Should().BeEquivalentTo(["cardName", "containerImage"],
            "because a suggestion is asked about a card or about a container image, and a client reads this document to know which");

        foreach (var parameter in parameters)
            parameter.GetProperty("in").GetString().Should().Be("query",
                $"because {parameter.GetProperty("name").GetString()} is part of the call, not of the url");

        var containerImage = parameters.First(parameter =>
            string.Equals(parameter.GetProperty("name").GetString(), "containerImage", StringComparison.Ordinal));
        containerImage.GetProperty("schema").GetProperty("type").GetString().Should().Be("array",
            "because the image references repeat, and a client that sends one of them gets a different answer");
    }

    [Fact]
    public async Task The_document_names_the_build_that_serves_it_and_the_session_that_guards_it()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        // When: the document and the settings answer are both asked for
        using var client = new ScenarioApiClient(environment);
        var document = await client.GetOpenApiDocumentAsync(cancellationToken);
        var settings = await client.GetSettingsAsync(cancellationToken);

        // Then: the document names the build that serves it, with the version the menu shows
        var info = document.GetProperty("info");
        info.GetProperty("title").GetString().Should().Be("Docker UI");

        // One version, read two ways: the document a script fetches and the settings the dashboard menu shows are
        // the same string, because both are the running build.
        info.GetProperty("version").GetString()
            .Should().Be(settings.GetProperty("version").GetString(),
                "because a client and a person reading the menu are told the same thing about this build");

        // Then: the three rules no url can tell a caller are written in the document
        // What a caller has to know before its first call: how a card is named, what a refusal looks like, and
        // how a setting is written.
        var description = info.GetProperty("description").GetString();
        description.Should().Contain("Docker:<project>", "because the card-key grammar is the first thing a client needs");
        description.Should().Contain("problem+json",
            "because a refusal is an RFC 9457 document, and a client that expects HTML reads a wrong answer");
        description.Should().Contain("merge patch",
            "because a card's settings verb patches: a client that sends the whole object erases what it left out");

        // Then: the session cookie is named as what every later call must send
        var scheme = document.GetProperty("components").GetProperty("securitySchemes").GetProperty("session");
        scheme.GetProperty("type").GetString().Should().Be("apiKey");
        scheme.GetProperty("in").GetString().Should().Be("cookie");
        scheme.GetProperty("name").GetString().Should().Be("dockerui.auth",
            "because the cookie the sign-in call hands back is what a script has to send on every later call");
    }

    /// <summary>
    /// The card list is the only place a client reads a card's state from, and the enum alone cannot be read
    /// correctly: 'transitioning' means the runtime marked the in-between itself (a health check that has not
    /// accepted a container, a pod being scheduled or drained), and it never means a stop someone asked for -
    /// a container inside its stop grace is reported as 'running'. So the document carries both halves: the
    /// schema names the values, the operation says which situation is not one of them.
    /// </summary>
    [Fact]
    public async Task The_document_names_the_card_states_and_says_a_stop_is_not_one_of_them()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);
        // When: the same document is read
        var document = await client.GetOpenApiDocumentAsync(cancellationToken);

        // Then: the schema names the three card states
        document.GetProperty("components").GetProperty("schemas")
            .GetProperty("AppState").GetProperty("enum")
            .EnumerateArray().Select(value => value.GetString()).ToArray()
            .Should().Equal(["running", "transitioning", "stopped"],
                "because a card's state is the roll-up of its units in this reading, and a client switches on these strings");

        // Then: and the app-list description says a stop inside its grace is not one of them
        OperationDefinition(document, "GET /api/apps").GetProperty("description").GetString()
            .Should().Contain("stop grace",
                "because the state a client is most likely to invent is one this build cannot answer - a stopping app looks like a running one to anyone that did not ask");
    }

    /// <summary>Every operation the document describes, as a verb, a path, and that operation's definition.</summary>
    static (string Operation, JsonElement Definition)[] DescribedCalls(JsonElement document) =>
        [.. document.GetProperty("paths").EnumerateObject()
            .SelectMany(pathEntry => pathEntry.Value.EnumerateObject()
                .Select(verbEntry => ($"{verbEntry.Name.ToUpperInvariant()} {pathEntry.Name}", verbEntry.Value)))];

    /// <summary>
    /// The definition of one operation, named the way <see cref="DescribedCalls"/> names it. A missing one is a
    /// missing route, which the coverage test reports; here it fails as 'no such operation' rather than quietly.
    /// </summary>
    static JsonElement OperationDefinition(JsonElement document, string operation) =>
        DescribedCalls(document)
            .First(call => string.Equals(call.Operation, operation, StringComparison.OrdinalIgnoreCase))
            .Definition;

    static bool HasSessionRequirement(JsonElement document, string operation) =>
        OperationDefinition(document, operation).TryGetProperty("security", out var security) &&
        security.GetArrayLength() > 0;

    static JsonElement.ArrayEnumerator Parameters(JsonElement operation) => operation.GetProperty("parameters").EnumerateArray();
}
