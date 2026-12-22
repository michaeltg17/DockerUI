using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace E2E.Tests.Auth;

/// <summary>
/// End-to-end tests for a dashboard whose credential is a file the deployment supplies
/// (<c>DockerUI:Auth.PasswordFile</c>): the API is closed until someone signs in, the
/// dashboard reports where the credential came from without ever revealing it, it offers no
/// way to change it, and rotating the file ends the sessions the old one created.
/// </summary>
[Trait("Scenario", "auth-password-file")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class PasswordFileScenarioTests(AuthPasswordFileEnvironment environment, BrowserFixture browser) : IClassFixture<AuthPasswordFileEnvironment>
{
    /// <summary>The password the scenario's credential file holds.</summary>
    const string Password = "e2e-dashboard-password";

    /// <summary>A second password, written to the same file by the rotation test.</summary>
    const string RotatedPassword = "e2e-dashboard-password-rotated";

    /// <summary>A password that is not the credential.</summary>
    const string WrongPassword = "wrong-password-4321";

    /// <summary>The path the credential file has inside the dashboard container.</summary>
    const string CredentialPathInContainer = "/run/secrets/dashboard-password";

    /// <summary>The scenario's credential file on the host (bind-mounted into the dashboard).</summary>
    static string CredentialFilePath => Paths.CombineE2e("scenarios/auth-password-file/secrets/dashboard-password");

    [Fact]
    public async Task A_locked_dashboard_answers_api_calls_with_a_401_problem()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var handler = new SocketsHttpHandler();
        using var api = new HttpClient(handler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };

        foreach (var path in new[] { "api/apps", "api/auth/me", "api/openapi.json" })
        {
            using var response = await api.GetAsync(new Uri(environment.BaseUrl, path), cancellationToken);
            response.StatusCode
                .Should().Be(HttpStatusCode.Unauthorized, $"because '{path}' is closed while a password is required");
            var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            mediaType.Should().Be(ProblemMediaType, "because the API reports problems as RFC 9457 documents");
            (await ReadDetailAsync(response, cancellationToken))
                .Should().Be("Not signed in.", "because the rejection says what is missing, not who is wrong");
        }

        // The container's own healthcheck cannot sign in, so the health routes stay public -
        // otherwise a password-protected dashboard would report itself unhealthy.
        foreach (var path in new[] { "health/live", "health/ready" })
        {
            using var health = await api.GetAsync(new Uri(environment.BaseUrl, path), cancellationToken);
            health.StatusCode.Should().Be(HttpStatusCode.OK, $"because '{path}' is probed without a session");
        }

        // The SPA document stays public too: that is how a browser reaches the login page at all.
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForLoginPageAsync();
    }

    [Fact]
    public async Task Signing_in_with_the_password_from_the_file_opens_the_dashboard()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var handler = new SocketsHttpHandler();
        using var api = new HttpClient(handler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };

        using (var anonymous = await api.GetAsync(new Uri(environment.BaseUrl, "api/apps"), cancellationToken))
            anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "because no session has been issued yet");

        using (var login = await PostJsonAsync(api, new Uri(environment.BaseUrl, "api/auth/login"), new { password = Password }, cancellationToken))
        {
            login.StatusCode.Should().Be(HttpStatusCode.OK, "because the password matches the credential file");

            // The response describes how it authenticates without naming the credential.
            using var status = JsonDocument.Parse(await login.Content.ReadAsStringAsync(cancellationToken));
            status.RootElement.GetProperty("mode").GetString().Should().Be("password");
            status.RootElement.GetProperty("source").GetString().Should().Be("passwordFile");
        }

        using (var signedIn = await api.GetAsync(new Uri(environment.BaseUrl, "api/apps"), cancellationToken))
            signedIn.StatusCode.Should().Be(HttpStatusCode.OK, "because the session the sign-in issued is accepted");

        // The same flow through the browser: the login form, then the dashboard.
        await using var context = await browser.NewContextAsync(environment);
        var page = new AppsPage(await context.NewPageAsync());
        await page.LoadAsync(environment.BaseUrl);
        await page.WaitForLoginPageAsync();
        await page.SubmitLoginAsync(Password);
        await page.WaitForSignedInAsync();
    }

    [Fact]
    public async Task A_wrong_password_is_refused_and_the_login_page_explains_where_the_password_comes_from()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var handler = new SocketsHttpHandler();
        using var api = new HttpClient(handler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };

        using (var login = await PostJsonAsync(api, new Uri(environment.BaseUrl, "api/auth/login"), new { password = WrongPassword }, cancellationToken))
        {
            login.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "because the password does not match the credential");
            (await ReadDetailAsync(login, cancellationToken)).Should().Be("Incorrect password.");
        }

        using (var apps = await api.GetAsync(new Uri(environment.BaseUrl, "api/apps"), cancellationToken))
            apps.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "because a refused sign-in issues no session");

        await using var context = await browser.NewContextAsync(environment);
        var page = new AppsPage(await context.NewPageAsync());
        await page.LoadAsync(environment.BaseUrl);
        await page.WaitForLoginPageAsync();
        await page.SubmitLoginAsync(WrongPassword);

        await page.LoginError.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await page.LoginError.InnerTextAsync()).Should().Be("Incorrect password.", "because the form shows the API's reason");

        // A user who cannot get in is not offered a reset: the card says the password is the
        // deployment's file, which is the honest answer and the one that leads to the operator.
        await page.PasswordSourceLink.ClickAsync();
        await page.PasswordSourceDialog.WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await page.PasswordSourceDialog.InnerTextAsync())
            .Should().Contain("file", "because the credential is the deployment's file, not a value to recover");
    }

    [Fact]
    public async Task The_status_endpoint_describes_the_credential_without_revealing_it()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var handler = new SocketsHttpHandler();
        using var api = new HttpClient(handler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };
        await SignInAsync(api, cancellationToken);

        using var response = await api.GetAsync(new Uri(environment.BaseUrl, "api/auth/me"), cancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK, "because a signed-in caller may ask how it is authenticated");

        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        root.GetProperty("mode").GetString().Should().Be("password");
        root.GetProperty("source").GetString().Should().Be("passwordFile", "because the password file supplied the credential");

        var credential = root.GetProperty("credential");
        credential.GetProperty("path").GetString().Should().Be(CredentialPathInContainer, "because naming the file is how an operator checks the wiring");
        credential.GetProperty("algorithm").GetString().Should().Be("argon2id");
        credential.GetProperty("memorySizeKiB").GetInt32().Should().BeGreaterThanOrEqualTo(19_456, "because a password file is verified through a memory-hard hash");
        credential.GetProperty("parallelism").GetInt32().Should().Be(1);

        body.Should().NotContain(Password, "because the credential itself is never sent to a client");
    }

    [Fact]
    public async Task The_dashboard_offers_no_way_to_change_its_own_password()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var handler = new SocketsHttpHandler();
        using var api = new HttpClient(handler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };
        await SignInAsync(api, cancellationToken);

        // The endpoint that used to change it is gone, and a client that asks for it is told so: an unknown
        // path under 'api/' is a missing resource, answered with the same problem document every other 404
        // in this API writes - even here, where a session was issued first. The page document would read
        // like an answer; this reads like the correction.
        using (var removed = await PostJsonAsync(
                   api,
                   new Uri(environment.BaseUrl, "api/auth/change-password"),
                   new { currentPassword = Password, newPassword = "whatever-the-user-chose" },
                   cancellationToken))
        {
            var mediaType = removed.Content.Headers.ContentType?.MediaType ?? string.Empty;

            removed.StatusCode.Should().Be(HttpStatusCode.NotFound, "because 'api/auth/change-password' is no longer an endpoint of this API");
            mediaType.Should().Be("application/problem+json",
                "because a signed-in client asking for a route that is gone gets the same answer an anonymous one does");

            var body = await removed.Content.ReadAsStringAsync(cancellationToken);
            body.Should().Contain("The API route '/api/auth/change-password' was not found.",
                "because the credential belongs to the deployment, and the answer says the route is what is missing");
        }

        await using var context = await browser.NewContextAsync(environment);
        var page = new AppsPage(await context.NewPageAsync());
        await page.LoadAsync(environment.BaseUrl);
        await page.WaitForLoginPageAsync();
        await page.SubmitLoginAsync(Password);
        await page.WaitForSignedInAsync();

        var menu = await page.OpenDashboardMenuAsync();
        (await AppsPage.MenuItem(menu, AppsPage.AuthenticationLabel).CountAsync())
            .Should().Be(1, "because the dashboard says how it authenticates");

        foreach (var label in new[] { "Set password", "Change password", "Remove password" })
        {
            (await AppsPage.MenuItem(menu, label).CountAsync())
                .Should().Be(0, $"'{label}' would edit a credential the deployment owns");
        }

        // The card names the file and the restart instead of offering a field.
        var dialog = await page.OpenAuthenticationDialogAsync();
        (await dialog.InnerTextAsync())
            .Should().Contain(CredentialPathInContainer, "because the card names the file the credential came from")
            .And.Contain("Restart the container", "because changing the credential is a deployment action, not an in-dashboard one");
    }

    [Fact]
    public async Task A_restart_keeps_its_sessions_and_a_rotated_credential_ends_them()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        try
        {
            using var handler = new SocketsHttpHandler();
            using var api = new HttpClient(handler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };
            await SignInAsync(api, cancellationToken);
            var appsUrl = new Uri(environment.BaseUrl, "api/apps");
            var loginUrl = new Uri(environment.BaseUrl, "api/auth/login");

            using var before = await api.GetAsync(appsUrl, cancellationToken);
            before.StatusCode.Should().Be(HttpStatusCode.OK, "because the session was issued for the current credential");

            // 'compose restart': the same container, so the session signing key and the
            // data-protection key ring survive and only the boot runs again. Without persisted
            // keys this would fail for the wrong reason and the next step would prove nothing.
            await environment.RestartDashboardAsync(cancellationToken);

            using var afterRestart = await api.GetAsync(appsUrl, cancellationToken);
            afterRestart.StatusCode.Should()
                .Be(HttpStatusCode.OK, "because a session outlives a restart: its keys are persisted, not per-process");

            WriteCredentialFile(RotatedPassword);
            await environment.RestartDashboardAsync(cancellationToken);

            // A second client proves the rotation itself first: if the file had not been picked up,
            // this is the assertion that says so, and the session one below would prove nothing.
            // It cannot reuse the first client - a successful sign-in there would replace the very
            // cookie whose fate is being tested.
            using var rotatedHandler = new SocketsHttpHandler();
            using var rotated = new HttpClient(rotatedHandler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };

            using var newPassword = await PostJsonAsync(rotated, loginUrl, new { password = RotatedPassword }, cancellationToken);
            newPassword.StatusCode.Should().Be(HttpStatusCode.OK, "because the rotated file is the credential now");

            using var stale = await api.GetAsync(appsUrl, cancellationToken);
            stale.StatusCode.Should()
                .Be(HttpStatusCode.Unauthorized, "because the session a rotated credential issued stops counting");

            // The answer must stay an API answer. A cookie handler redirects an authenticated principal
            // it refuses, and a fetch client follows that redirect into the SPA document: a 200 of HTML
            // where a 401 belongs is how a stale session would look like a working dashboard.
            stale.Content.Headers.ContentType?.MediaType
                .Should().Be(ProblemMediaType, "because a refused session is answered as a problem, not as a redirect to a document");

            using var oldPassword = await PostJsonAsync(rotated, loginUrl, new { password = Password }, cancellationToken);
            oldPassword.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "because the old password is no longer the credential");
        }
        finally
        {
            WriteCredentialFile(Password);
            await environment.RestartDashboardAsync(CancellationToken.None);
        }
    }

    /// <summary>How long one API call in this scenario may take.</summary>
    static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(15);

    /// <summary>The media type the API's problem documents are served as.</summary>
    const string ProblemMediaType = "application/problem+json";

    /// <summary>Posts a JSON body with the session cookie kept; the sign-in body is a small JSON object.</summary>
    static async Task<HttpResponseMessage> PostJsonAsync(HttpClient client, Uri uri, object body, CancellationToken cancellationToken)
    {
        using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return await client.PostAsync(uri, content, cancellationToken);
    }

    /// <summary>
    /// Signs the given client in with the scenario's password. A credential the tests cannot sign in
    /// with makes every later assertion meaningless, so this says so by name.
    /// </summary>
    async Task SignInAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var login = await PostJsonAsync(
            client,
            new Uri(environment.BaseUrl, "api/auth/login"),
            new { password = Password },
            cancellationToken);

        if (!login.IsSuccessStatusCode)
            throw new InvalidOperationException($"Could not sign in with the scenario's password: {(int)login.StatusCode} {login.ReasonPhrase}.");
    }

    static async Task<string> ReadDetailAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return document.RootElement.GetProperty("detail").GetString() ?? string.Empty;
    }

    /// <summary>
    /// Replaces the scenario's credential file. Truncating the existing file rather than
    /// replacing it keeps the inode the dashboard's bind mount points at.
    /// </summary>
    static void WriteCredentialFile(string password) => File.WriteAllText(CredentialFilePath, password + Environment.NewLine);
}
