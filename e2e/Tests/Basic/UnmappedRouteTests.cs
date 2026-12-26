using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using System.Net;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// What the dashboard answers for a route it does not own - the one answer a client that is not this UI
/// reads most often, because it is the answer to a path that was typed wrong.
/// </summary>
/// <remarks>
/// <para>
/// A path under <c>api/</c> is a resource the API does not have, and the app used to answer it with its own
/// <c>index.html</c> and a 200. To a browser that is invisible - the SPA takes over and shows its own
/// not-found - but a script, an agent tool or an orchestrator probing a path it guessed is told "here is
/// your answer" when the truth is "no endpoint owns this route". A 200 that is not the resource is the one
/// answer a client cannot be trusted to notice.
/// </para>
/// <para>
/// A path that is not under <c>api/</c> is the page's own route, and the page is the right answer for it:
/// that is how a deep link survives a refresh. So both halves are asserted here - the boundary is only
/// correct if the other side of it still works.
/// </para>
/// </remarks>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class UnmappedRouteTests(BasicEnvironment environment) : IAsyncLifetime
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
    /// Every shape of "there is no such endpoint": a path nobody ever mapped, a path under a route that is
    /// mapped, the prefix on its own, and the prefix in another case - routes are matched without regard to
    /// case, so an unmatched path under them has to be refused the same way.
    /// </summary>
    [Theory]
    [InlineData("api/does-not-exist", "/api/does-not-exist")]
    [InlineData("api/apps/does-not-exist", "/api/apps/does-not-exist")]
    [InlineData("api/apps/hub/nonsense", "/api/apps/hub/nonsense")]
    [InlineData("api", "/api")]
    [InlineData("API/Does-Not-Exist", "/API/Does-Not-Exist")]
    public async Task A_path_under_the_api_prefix_is_answered_as_a_missing_resource(string path, string expectedPath)
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // When: a path under the api prefix is asked for
        using var response = await client.GetUnmappedRouteAsync(path, cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: the answer is a 404 problem document naming that path
        problem.Status.Should().Be((int)HttpStatusCode.NotFound,
            $"because '{path}' is not an endpoint of this API, whatever the page would do with it");
        problem.ContentType.Should().Be("application/problem+json",
            "because a client that is not a browser reads answers, not markup");
        problem.Type.Should().Be("https://tools.ietf.org/html/rfc9110#section-15.5.5");
        problem.Detail.Should().Be($"The API route '{expectedPath}' was not found.",
            "because the path that was asked for is the thing to correct");
        problem.Instance.Should().Be(expectedPath);
    }

    /// <summary>
    /// The other side of the same line: a path the page owns is answered by the page. A dashboard whose
    /// deep links 404 on refresh is a broken app, so guarding the API prefix must not widen to the whole
    /// application.
    /// </summary>
    [Fact]
    public async Task A_path_the_page_owns_is_still_answered_with_the_page()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // When: a path the page owns is asked for
        using var response = await client.GetUnmappedRouteAsync("some/deep/page/route", cancellationToken);

        // Then: the page document is served, as a deep link needs
        response.StatusCode.Should().Be(HttpStatusCode.OK, "because the SPA resolves its own routes");
        response.Content.Headers.ContentType?.MediaType
            .Should().Be("text/html", "because this is the document, not a problem");

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        body.Should().Contain("<div id=\"root\">", "because the page is served, so the refresh lands where the link said");
    }

    /// <summary>
    /// A route that exists, asked with a verb it does not take, gets the same answer as a path that is not
    /// there at all. This app maps a fallback, and a fallback that matches every path is why endpoint routing
    /// never reports 405 here - that was already true before this guard existed, when the answer was a page.
    /// Pinned so the shape of the answer is known rather than assumed, and so a wrong verb is at least
    /// answered as the refusal it is.
    /// </summary>
    [Fact]
    public async Task A_real_route_asked_with_the_wrong_verb_is_answered_as_a_route_that_is_not_there()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // When: a real route is asked with a verb it does not take
        using var response = await client.GetUnmappedRouteAsync("api/apps/start", cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: it is answered as a route that is not there
        problem.Status.Should().Be((int)HttpStatusCode.NotFound, "because no endpoint answers GET here, whatever POST does");
        problem.ContentType.Should().Be("application/problem+json");
        problem.Detail.Should().Be("The API route '/api/apps/start' was not found.");
    }
}
