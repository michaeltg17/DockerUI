using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using E2E.Tests.Basic;
using System.Net;
using System.Text.Json;
using Xunit;

namespace E2E.Tests.Auth;

/// <summary>
/// End-to-end tests for the other half of the auth boundary: a dashboard configured
/// <c>DockerUI:Auth.Mode: "Open"</c> asks for no password, so the API stays reachable without a
/// session, the status endpoint is public, and no sign-in cookie is issued - there is no
/// credential to tie one to.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class OpenModeScenarioTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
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

    /// <summary>How long one API call in this scenario may take.</summary>
    static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(15);
    [Fact]
    public async Task An_open_dashboard_answers_its_api_without_a_session()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var handler = new SocketsHttpHandler();
        using var api = new HttpClient(handler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };

        using var apps = await api.GetAsync(new Uri(environment.BaseUrl, "api/apps"), cancellationToken);
        apps.StatusCode.Should().Be(HttpStatusCode.OK, "because an open dashboard has no session to ask for");

        using var response = await api.GetAsync(new Uri(environment.BaseUrl, "api/auth/me"), cancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK, "because the status endpoint is public in open mode - that is how the SPA learns not to ask for a password");

        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("mode").GetString().Should().Be("open");

        // There is no credential, so there is nothing to describe and nothing to leak.
        document.RootElement.GetProperty("credential").ValueKind.Should().Be(JsonValueKind.Null);
        body.Should().NotContain("appsettings", "because the status endpoint describes the mode, not the settings file");
    }

    [Fact]
    public async Task A_sign_in_request_on_an_open_dashboard_issues_no_session_because_there_is_nothing_to_verify()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var handler = new SocketsHttpHandler();
        using var api = new HttpClient(handler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };

        using var content = new StringContent("{\"password\":\"anything-at-all\"}", System.Text.Encoding.UTF8, "application/json");
        using var login = await api.PostAsync(new Uri(environment.BaseUrl, "api/auth/login"), content, cancellationToken);

        login.StatusCode.Should().Be(HttpStatusCode.OK, "because open mode has no credential to fail against");
        (login.Headers.Contains("Set-Cookie") && login.Headers.GetValues("Set-Cookie").Any(value => value.Contains("dockerui.auth", StringComparison.Ordinal)))
            .Should().BeFalse("because a session would need a credential to be tied to");
    }

    [Fact]
    public async Task An_open_dashboard_opens_straight_to_the_app_list()
    {
        await using var context = await browser.NewContextAsync(environment);
        var page = new AppsPage(await context.NewPageAsync());
        await page.LoadAsync(environment.BaseUrl);

        // The wait is part of the assertion, not decoration: a count taken straight after
        // navigation races React's first render and reads zero rows either way. Reaching the
        // app list *is* the claim - an open dashboard has no login gate in front of it.
        await page.WaitForSignedInAsync();

        (await page.LoginPasswordBox.CountAsync())
            .Should().Be(0, "because an open dashboard shows no login form");

        // The menu still reports how it authenticates: 'open' is a mode an operator chose, and the
        // card is where a dashboard that should have a credential says how to turn one on.
        var dialog = await page.OpenAuthenticationDialogAsync();
        (await dialog.InnerTextAsync())
            .Should().Contain("open to anyone", "because the card states the mode the settings chose")
            .And.Contain("Restart the container", "because turning a password on is a deployment action, not an in-dashboard one");
    }
}
