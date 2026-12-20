using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using System.Net;
using System.Text.Json;
using Xunit;

namespace E2E.Tests.Auth;

/// <summary>
/// End-to-end tests for a credential supplied as a hash file (<c>DockerUI:Auth.AdminPasswordHashFile</c>):
/// the deployment holds no password at all, only a PHC string, and a sign-in is checked against
/// it exactly as written.
/// </summary>
[Trait("Scenario", "auth-hash-file")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class HashFileScenarioTests(AuthHashFileEnvironment environment) : IClassFixture<AuthHashFileEnvironment>
{
    /// <summary>The password the scenario's checked-in verifier was made for.</summary>
    const string Password = "hunter2";

    /// <summary>A password that verifier was not made for.</summary>
    const string WrongPassword = "wrong-password-4321";

    /// <summary>The path the hash file has inside the dashboard container.</summary>
    const string HashPathInContainer = "/run/secrets/dashboard-hash";

    /// <summary>The digest section of the scenario's verifier, which must never come back in a response.</summary>
    const string HashDigestInFixture = "9dzn6OYzH4VILTZyq3hAt5wVM0TIkfA4Gxs7W93u26I";

    /// <summary>How long one API call in this scenario may take.</summary>
    static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task A_deployment_that_holds_only_a_hash_still_signs_the_right_password_in()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var handler = new SocketsHttpHandler();
        using var api = new HttpClient(handler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };

        using (var anonymous = await api.GetAsync(new Uri(environment.BaseUrl, "api/apps"), cancellationToken))
            anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "because a hash file still means a closed dashboard");

        using (var refused = await PostLoginAsync(api, WrongPassword, cancellationToken))
            refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "because the verifier does not match that password");

        using (var login = await PostLoginAsync(api, Password, cancellationToken))
        {
            login.StatusCode.Should().Be(HttpStatusCode.OK, "because the password hashes to the verifier the file holds");

            using var status = JsonDocument.Parse(await login.Content.ReadAsStringAsync(cancellationToken));
            status.RootElement.GetProperty("source").GetString()
                .Should().Be("hashFile", "because the credential is the hash, not a password read from a file");
        }

        using var apps = await api.GetAsync(new Uri(environment.BaseUrl, "api/apps"), cancellationToken);
        apps.StatusCode.Should().Be(HttpStatusCode.OK, "because the session the accepted password issued is valid");
    }

    [Fact]
    public async Task The_status_endpoint_names_the_hash_file_and_never_shows_the_hash()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var handler = new SocketsHttpHandler();
        using var api = new HttpClient(handler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };

        using (var login = await PostLoginAsync(api, Password, cancellationToken))
            login.EnsureSuccessStatusCode();

        using var response = await api.GetAsync(new Uri(environment.BaseUrl, "api/auth/me"), cancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK, "because a signed-in caller may ask where its credential comes from");

        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        using var document = JsonDocument.Parse(body);
        var credential = document.RootElement.GetProperty("credential");
        credential.GetProperty("path").GetString().Should().Be(HashPathInContainer, "because naming the file is how an operator checks a gitops credential");
        credential.GetProperty("algorithm").GetString().Should().Be("argon2id");
        credential.GetProperty("memorySizeKiB").GetInt32().Should().Be(65_536, "because a hash file reports the work factor it was written with, not this build's default");

        body.Should().NotContain(HashDigestInFixture, "because the verifier is a credential: naming the file is enough, echoing its contents is not")
            .And.NotContain(Password, "because this deployment never held the password to begin with");
    }

    static async Task<HttpResponseMessage> PostLoginAsync(HttpClient client, string password, CancellationToken cancellationToken)
    {
        using var content = new StringContent(JsonSerializer.Serialize(new { password }), System.Text.Encoding.UTF8, "application/json");
        return await client.PostAsync(new Uri(client.BaseAddress!, "api/auth/login"), content, cancellationToken);
    }
}
