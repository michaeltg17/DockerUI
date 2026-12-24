using AwesomeAssertions;
using E2E.Api;
using E2E.Playwright;
using Microsoft.Playwright;
using System.Net;
using System.Text.Json;
using Xunit;

namespace E2E.Tests.Auth;

/// <summary>
/// The other half of <see cref="HashFileScenarioTests"/>: what a locked dashboard owes the caller who has
/// not signed in, and what it owes the one who has. None of this is about hashing - a credential is a
/// credential - so these are the claims that lived with the removed password-file scenario and had to keep
/// a home: the 401 surface before a session exists, the browser's sign-in path, the login page's answer to
/// a person who cannot get in, the fact that no verb changes the credential, and what rotating it does to
/// the sessions the old one issued. The status endpoint's contract is in the other part of this class,
/// beside the test that already read the same response.
/// </summary>
public sealed partial class HashFileScenarioTests
{
    /// <summary>
    /// A second password, whose verifier this scenario also keeps (<c>secrets/dashboard-hash-rotated</c>).
    /// The rotation test puts that file's contents in the place the dashboard reads, which is what a real
    /// rotation looks like from here: a different credential for a different password.
    /// </summary>
    const string RotatedPassword = "hunter2-rotated";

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
    public async Task Signing_in_through_the_login_page_opens_the_dashboard()
    {
        // The API round trip - 401, sign-in, a session that counts - is the other part of this class's
        // first test. What is claimed here is the path a person takes instead: the dashboard a browser
        // reaches through the login form. A deployment that holds only a verifier still has to be usable
        // by someone typing a password.
        await using var context = await browser.NewContextAsync(environment);
        var page = new AppsPage(await context.NewPageAsync());
        await page.LoadAsync(environment.BaseUrl);
        await page.WaitForLoginPageAsync();
        await page.SubmitLoginAsync(Password);
        await page.WaitForSignedInAsync();

        // The wait above only says the form is gone. What a person's next click needs is the session that
        // form created, so the claim here is the browser's own next request: same-origin, carrying the cookie
        // the login set, answered as the dashboard rather than with the 401 the form replaced.
        var ownRequest = await page.Page.EvaluateAsync<int>(
            "([route]) => fetch(route, { credentials: 'same-origin' }).then((response) => response.status)",
            ScenarioApiClient.SettingsRoute);
        ownRequest.Should().Be(200, "because the page a person lands on holds the session that made it");
    }

    [Fact]
    public async Task A_wrong_password_is_refused_and_the_login_page_explains_where_the_password_comes_from()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var handler = new SocketsHttpHandler();
        using var api = new HttpClient(handler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };

        using (var login = await PostLoginAsync(api, WrongPassword, cancellationToken))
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
            mediaType.Should().Be(ProblemMediaType,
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

        // The card names the file and the restart instead of offering a field, and names the command that
        // makes a new credential - the one thing an operator who holds only this image can do next.
        var dialog = await page.OpenAuthenticationDialogAsync();
        (await dialog.InnerTextAsync())
            .Should().Contain(HashPathInContainer, "because the card names the file the credential came from")
            .And.Contain("Restart the container", "because changing the credential is a deployment action, not an in-dashboard one")
            .And.Contain("--hash-password", "because a new credential is made by the image, and the card is where that is said");
    }

    [Fact]
    public async Task A_restart_keeps_its_sessions_and_a_rotated_credential_ends_them()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // Both files are read before anything is overwritten: the first is what the test puts back
        // afterwards, the second is the credential it rotates to. A verifier for the rotated password is a
        // fixture rather than a '--hash-password' run at this moment because the rotation is what is under
        // test - a fresh hash would only add a second thing that could fail.
        var currentHash = (await File.ReadAllTextAsync(CredentialFilePath, cancellationToken)).Trim();
        var rotatedHash = (await File.ReadAllTextAsync(RotatedCredentialPath, cancellationToken)).Trim();

        try
        {
            using var handler = new SocketsHttpHandler();
            using var api = new HttpClient(handler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };
            await SignInAsync(api, cancellationToken);
            var appsUrl = new Uri(environment.BaseUrl, "api/apps");

            using var before = await api.GetAsync(appsUrl, cancellationToken);
            before.StatusCode.Should().Be(HttpStatusCode.OK, "because the session was issued for the current credential");

            // 'compose restart': the same container, so the session signing key and the
            // data-protection key ring survive and only the boot runs again. Without persisted
            // keys this would fail for the wrong reason and the next step would prove nothing.
            await environment.RestartDashboardAsync(cancellationToken);

            using var afterRestart = await api.GetAsync(appsUrl, cancellationToken);
            afterRestart.StatusCode.Should()
                .Be(HttpStatusCode.OK, "because a session outlives a restart: its keys are persisted, not per-process");

            WriteCredentialHash(rotatedHash);
            await environment.RestartDashboardAsync(cancellationToken);

            // A second client proves the rotation itself first: if the file had not been picked up,
            // this is the assertion that says so, and the session one below would prove nothing.
            // It cannot reuse the first client - a successful sign-in there would replace the very
            // cookie whose fate is being tested.
            using var rotatedHandler = new SocketsHttpHandler();
            using var rotated = new HttpClient(rotatedHandler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };

            using var newPassword = await PostLoginAsync(rotated, RotatedPassword, cancellationToken);
            newPassword.StatusCode.Should().Be(HttpStatusCode.OK, "because the rotated file is the credential now");

            using var stale = await api.GetAsync(appsUrl, cancellationToken);
            stale.StatusCode.Should()
                .Be(HttpStatusCode.Unauthorized, "because the session a rotated credential issued stops counting");

            // The answer must stay an API answer. A cookie handler redirects an authenticated principal
            // it refuses, and a fetch client follows that redirect into the SPA document: a 200 of HTML
            // where a 401 belongs is how a stale session would look like a working dashboard.
            stale.Content.Headers.ContentType?.MediaType
                .Should().Be(ProblemMediaType, "because a refused session is answered as a problem, not as a redirect to a document");

            using var oldPassword = await PostLoginAsync(rotated, Password, cancellationToken);
            oldPassword.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "because the old password is no longer the credential");
        }
        finally
        {
            WriteCredentialHash(currentHash);
            await environment.RestartDashboardAsync(CancellationToken.None);
        }
    }

    /// <summary>The scenario's credential file on the host (bind-mounted into the dashboard).</summary>
    string CredentialFilePath => FixtureHashPath(environment.DashboardDirectory);

    /// <summary>The second verifier this scenario keeps, read by the rotation test and never mounted.</summary>
    string RotatedCredentialPath => SecretPath(environment.DashboardDirectory, "dashboard-hash-rotated");

    /// <summary>
    /// Replaces the scenario's credential file. Truncating the existing file rather than
    /// replacing it keeps the inode the dashboard's bind mount points at. The line ending is
    /// written as LF rather than the host's: the file is a committed fixture, and a test run
    /// on Windows should not leave it differing by a byte nobody chose.
    /// </summary>
    void WriteCredentialHash(string hash) => File.WriteAllText(CredentialFilePath, hash + "\n");

    /// <summary>Posts a JSON body with the session cookie kept; the sign-in body is a small JSON object.</summary>
    static async Task<HttpResponseMessage> PostJsonAsync(HttpClient client, Uri uri, object body, CancellationToken cancellationToken)
    {
        using var content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json");
        return await client.PostAsync(uri, content, cancellationToken);
    }

    /// <summary>
    /// Signs the given client in with the scenario's password. A credential the tests cannot sign in
    /// with makes every later assertion meaningless, so this says so by name.
    /// </summary>
    static async Task SignInAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var login = await PostLoginAsync(client, Password, cancellationToken);

        if (!login.IsSuccessStatusCode)
            throw new InvalidOperationException($"Could not sign in with the scenario's password: {(int)login.StatusCode} {login.ReasonPhrase}.");
    }

    static async Task<string> ReadDetailAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return document.RootElement.GetProperty("detail").GetString() ?? string.Empty;
    }
}
