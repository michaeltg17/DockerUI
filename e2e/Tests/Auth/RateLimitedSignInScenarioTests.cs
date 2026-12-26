using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace E2E.Tests.Auth;

/// <summary>
/// End-to-end tests for the sign-in route's attempt limit (<c>DockerUI:Auth.MaxLoginAttemptsPerWindow</c>).
/// A single password with no username is a brute-force target, so the route stops answering after a
/// bounded number of attempts from one client and says so as a problem document instead of spending
/// another Argon2id verification on it.
/// </summary>
[Trait("Scenario", "auth-rate-limited")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class RateLimitedSignInScenarioTests(AuthRateLimitedEnvironment environment) : IClassFixture<AuthRateLimitedEnvironment>
{
    /// <summary>The attempts the scenario's settings allow per client and window.</summary>
    const int AllowedAttempts = 2;

    /// <summary>The password the scenario's credential file holds.</summary>
    const string Password = "e2e-rate-limited-password";

    /// <summary>A password that is not the credential.</summary>
    const string WrongPassword = "wrong-password-4321";

    /// <summary>How long one API call in this scenario may take.</summary>
    static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(15);

    /// <summary>The media type the API's problem documents are served as.</summary>
    const string ProblemMediaType = "application/problem+json";

    /// <summary>The detail the rejection is expected to carry, quoted from the API's rejection handler.</summary>
    const string RejectionDetail = "Too many sign-in attempts; try again later.";

    [Fact]
    public async Task Attempts_past_the_limit_are_refused_before_the_password_is_checked()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var handler = new SocketsHttpHandler();
        using var api = new HttpClient(handler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };
        var loginUrl = new Uri(environment.BaseUrl, "api/auth/login");

        // When: the allowed number of attempts is spent on wrong passwords
        // The budget is spent on wrong passwords: what is being counted is the attempt, and a wrong
        // one also keeps the refused calls below from looking like successful sign-ins.
        for (var attempt = 1; attempt <= AllowedAttempts; attempt++)
        {
            using var within = await PostJsonAsync(api, loginUrl, WrongPassword, cancellationToken);
            // Then: each of them is refused as a wrong password, not as a rate limit
            within.StatusCode.Should().Be(HttpStatusCode.Unauthorized, $"because attempt {attempt} is inside the {AllowedAttempts} the settings allow");
        }

        // When: one attempt more is made
        using var rejected = await PostJsonAsync(api, loginUrl, WrongPassword, cancellationToken);
        // Then: it is refused before the password is checked, as a problem document that says to wait
        rejected.StatusCode.Should().Be(HttpStatusCode.TooManyRequests, $"because attempt {AllowedAttempts + 1} is past the limit");

        rejected.Content.Headers.ContentType?.MediaType
            .Should().Be(ProblemMediaType, "because a refused attempt is reported the way every other API failure is");

        using var document = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync(cancellationToken));
        document.RootElement.GetProperty("detail").GetString()
            .Should().Be(RejectionDetail, "because the message says to wait, which is the one thing the caller can do with it");

        // Then: the correct password is refused too while the window is full
        // The limit is on the route, not on the answer: the correct password is refused too while the
        // window is full, which is what makes the cost of a brute force bounded rather than priced.
        using var rightPassword = await PostJsonAsync(api, loginUrl, Password, cancellationToken);
        rightPassword.StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "because the limit counts sign-in attempts, not failures");
    }

    /// <summary>Posts a sign-in body for one password.</summary>
    static async Task<HttpResponseMessage> PostJsonAsync(HttpClient client, Uri uri, string password, CancellationToken cancellationToken)
    {
        using var content = new StringContent(
            JsonSerializer.Serialize(new { password }),
            Encoding.UTF8,
            "application/json");

        return await client.PostAsync(uri, content, cancellationToken);
    }
}
