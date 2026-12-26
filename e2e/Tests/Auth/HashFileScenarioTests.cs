using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace E2E.Tests.Auth;

/// <summary>
/// End-to-end tests for a credential supplied as a hash file (<c>DockerUI:Auth.PasswordHashFile</c>):
/// the deployment holds no password at all, only a PHC string, and a sign-in is checked against
/// it exactly as written.
/// <para>
/// The other half of that arrangement is where such a file comes from: the image's own
/// <c>--hash-password</c> / <c>--verify-password</c> verbs, tested here against the same credential the
/// dashboard in this scenario verifies against. A hash the app accepts and a hash the CLI prints have
/// to be the same bytes, and on a Windows host that command is the only way to make one.
/// </para>
/// <para>
/// This is the only dashboard in the suite with a credential this build can start, so it is also where
/// the signed-in contract is asserted - the surface that answers 401 before anyone signs in, the login
/// page, what the status endpoint reveals, the absence of a change-password verb, and what a rotated
/// credential does to the sessions an old one created. Those are in <c>HashFileScenarioTests.SignIn.cs</c>,
/// the other half of this partial class: one scenario, one compose cycle, and no suggestion that hashing
/// rather than verifying is what makes a session work.
/// </para>
/// </summary>
[Trait("Scenario", "auth-hash-file")]
[Collection(nameof(E2eCollectionFixture))]
public sealed partial class HashFileScenarioTests(AuthHashFileEnvironment environment, BrowserFixture browser) : IClassFixture<AuthHashFileEnvironment>
{
    /// <summary>The password the scenario's checked-in verifier was made for.</summary>
    const string Password = "hunter2";

    /// <summary>A password that verifier was not made for.</summary>
    const string WrongPassword = "wrong-password-4321";

    /// <summary>The path the hash file has inside the dashboard container.</summary>
    const string HashPathInContainer = "/run/secrets/dashboard-hash";

    /// <summary>The dashboard service in this scenario's compose file (what 'compose run' starts).</summary>
    const string DashboardService = "docker-ui";

    /// <summary>The digest section of the scenario's verifier, which must never come back in a response.</summary>
    const string HashDigestInFixture = "9dzn6OYzH4VILTZyq3hAt5wVM0TIkfA4Gxs7W93u26I";

    /// <summary>How long one API call in this scenario may take.</summary>
    static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(15);

    /// <summary>The media type the API's problem documents are served as.</summary>
    const string ProblemMediaType = "application/problem+json";

    [Fact]
    public async Task A_deployment_that_holds_only_a_hash_still_signs_the_right_password_in()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var handler = new SocketsHttpHandler();
        using var api = new HttpClient(handler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };

        // When: the closed dashboard is asked, then signed in with the wrong password and then the right one
        using (var anonymous = await api.GetAsync(new Uri(environment.BaseUrl, "api/apps"), cancellationToken))
            anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "because a hash file still means a closed dashboard");

        using (var refused = await PostLoginAsync(api, WrongPassword, cancellationToken))
            refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "because the verifier does not match that password");

        using (var login = await PostLoginAsync(api, Password, cancellationToken))
            login.StatusCode.Should().Be(HttpStatusCode.OK, "because the password hashes to the verifier the file holds");

        // Then: the session the right password issued answers the app list
        using var apps = await api.GetAsync(new Uri(environment.BaseUrl, "api/apps"), cancellationToken);
        apps.StatusCode.Should().Be(HttpStatusCode.OK, "because the session the accepted password issued is valid");
    }

    [Fact]
    public async Task The_status_endpoint_names_the_hash_file_and_never_shows_the_hash()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var handler = new SocketsHttpHandler();
        using var api = new HttpClient(handler) { BaseAddress = environment.BaseUrl, Timeout = ApiTimeout };

        using (var login = await PostLoginAsync(api, Password, cancellationToken))
            login.EnsureSuccessStatusCode();

        // When: a signed-in caller asks where its credential comes from
        using var response = await api.GetAsync(new Uri(environment.BaseUrl, "api/auth/me"), cancellationToken);
        // Then: the endpoint answers, and names the file and the parameters inside it
        response.StatusCode.Should().Be(HttpStatusCode.OK, "because a signed-in caller may ask where its credential comes from");

        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("mode").GetString().Should().Be("password", "because a credential was supplied");

        var credential = document.RootElement.GetProperty("credential");
        credential.GetProperty("path").GetString().Should().Be(HashPathInContainer, "because naming the file is how an operator checks a gitops credential");
        credential.GetProperty("algorithm").GetString().Should().Be("argon2id");
        credential.GetProperty("memorySizeKiB").GetInt32().Should().Be(65_536, "because a hash file reports the work factor it was written with, not this build's default");
        credential.GetProperty("parallelism").GetInt32().Should().Be(1, "because the file's own parameters are what a sign-in is priced with");

        // Then: the verifier's own bytes never come back
        body.Should().NotContain(HashDigestInFixture, "because the verifier is a credential: naming the file is enough, echoing its contents is not")
            .And.NotContain(Password, "because this deployment never held the password to begin with");
    }

    /// <summary>
    /// The image's two password verbs. The api's <c>PasswordCommands</c> names them; the e2e project
    /// does not reference the api assembly, so they are repeated here the way the app-state file's
    /// name is (<see cref="E2E.Environments.ScenarioEnvironment"/>).
    /// </summary>
    const string HashVerb = "--hash-password";

    const string VerifyVerb = "--verify-password";

    /// <summary>A file this scenario keeps under its <c>secrets/</c> directory.</summary>
    static string SecretPath(string scenarioDirectory, string name) => Path.Combine(scenarioDirectory, "secrets", name);

    /// <summary>Where the scenario's credential file lives on the host, as the compose file mounts it.</summary>
    static string FixtureHashPath(string scenarioDirectory) => SecretPath(scenarioDirectory, "dashboard-hash");

    /// <summary>
    /// Runs one of the image's password verbs the way a deployment runs it: <c>compose run</c> makes a
    /// one-off container out of the scenario's own dashboard service, so the image, the entrypoint and
    /// the mounts are the ones this scenario is about, and its coverage lands in this scenario's sink -
    /// and the password goes in on stdin, which is the only way those verbs take it.
    /// </summary>
    static Task<DockerResult> RunPasswordVerbAsync(
        string scenarioDirectory,
        string verb,
        string? hashArgument,
        string passwordOnStdin,
        CancellationToken cancellationToken)
    {
        var arguments = new List<string> { "compose", "run", "--rm", "-T", DashboardService, verb };

        if (hashArgument is not null)
            arguments.Add(hashArgument);

        return DockerCli.RunWithStdinAsync(scenarioDirectory, [.. arguments], passwordOnStdin, cancellationToken);
    }

    /// <summary>
    /// A PHC string as the api writes one: algorithm, version, parameters, salt and digest, all
    /// base64 without padding. Matched anywhere in the output rather than line by line, because the
    /// e2e image runs the app under the coverage collector and its own lines share stdout.
    /// </summary>
    [GeneratedRegex(@"\$argon2id\$v=19\$m=\d+,t=\d+,p=\d+\$[A-Za-z0-9/+]{8,}\$[A-Za-z0-9/+]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex PrintedHashRegex();

    [Fact]
    public async Task The_image_prints_a_hash_for_a_password_on_stdin_and_verifies_that_same_hash()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // When: a password is piped to the image's hash verb
        var printed = await RunPasswordVerbAsync(environment.DashboardDirectory, HashVerb, null, Password, cancellationToken);
        // Then: it prints a PHC string
        printed.ExitCode.Should().Be(0, "because a password was supplied and hashing it is what this verb is for");

        var hash = PrintedHashRegex().Match(printed.StandardOutput).Value;
        hash.Should().NotBeEmpty($"because a PHC string is the only thing this verb is meant to print." +
            $"\n--- stdout ---\n{printed.StandardOutput}" +
            $"\n--- stderr ---\n{printed.StandardError}");

        // When: that hash is verified against the password it was made from
        var accepted = await RunPasswordVerbAsync(environment.DashboardDirectory, VerifyVerb, hash, Password, cancellationToken);
        // Then: the command says ok
        accepted.ExitCode.Should().Be(0, "because the hash was made from that password");
        accepted.StandardOutput.Should().MatchRegex(@"(?m)^ok$", "because the words are what a calling script greps for, next to the exit code");

        // When: the same hash is verified against a different password
        var refused = await RunPasswordVerbAsync(environment.DashboardDirectory, VerifyVerb, hash, WrongPassword, cancellationToken);
        // Then: the command says mismatch, as a result rather than an error
        refused.ExitCode.Should().Be(1, "because a password that does not match is a result, not a broken command");
        refused.StandardOutput.Should().MatchRegex(@"(?m)^mismatch$", "because the two words are the answer a script distinguishes between");
    }

    [Fact]
    public async Task The_verifying_verb_reads_the_same_credential_file_the_running_dashboard_verifies_against()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // Given
        // The file this scenario's dashboard signs people in against (the test above proves it accepts
        // Password), read from the host side of the same mount. One format, one reader: that is the
        // whole claim a deployment relies on when it mints its credential with '--hash-password'.
        var stored = (await File.ReadAllTextAsync(FixtureHashPath(environment.DashboardDirectory), cancellationToken)).Trim();

        // When: the credential file the running dashboard verifies against is given to the verify verb
        var result = await RunPasswordVerbAsync(environment.DashboardDirectory, VerifyVerb, stored, Password, cancellationToken);

        // Then: the cli accepts it, in the same words the app does
        result.ExitCode.Should().Be(0, "because the CLI and the app read one format: the hash this deployment holds is the hash '--verify-password' accepts");
        result.StandardOutput.Should().MatchRegex(@"(?m)^ok$", "because the credential file is not a format the CLI would refuse");
    }

    [Fact]
    public async Task Each_verb_names_the_input_it_was_not_given_rather_than_guessing_one()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;

        // When: the hash verb is run with nothing on stdin
        var withoutPassword = await RunPasswordVerbAsync(environment.DashboardDirectory, HashVerb, null, string.Empty, cancellationToken);
        // Then: the usage error says where it reads the password
        withoutPassword.ExitCode.Should().Be(2, "because an empty stdin is not a password of length zero");
        (withoutPassword.StandardError + withoutPassword.StandardOutput)
            .Should().Contain("stdin", "because the fix is to pipe the password in, and that is only actionable if the message says where it reads")
            .And.Contain(HashVerb, "because the message is also the command to run");

        // When: the verify verb is run without a hash
        var withoutHash = await RunPasswordVerbAsync(environment.DashboardDirectory, VerifyVerb, null, Password, cancellationToken);
        // Then: the usage line is the answer
        withoutHash.ExitCode.Should().Be(2, "because a password cannot be checked against a hash that was not given");
        (withoutHash.StandardError + withoutHash.StandardOutput).Should().Contain(VerifyVerb, "because the usage line is the fix");

        // When: the verify verb is given text that is not a hash
        var unreadableHash = await RunPasswordVerbAsync(environment.DashboardDirectory, VerifyVerb, "not-a-hash", Password, cancellationToken);
        // Then: the message says it is not a hash, not that the password is wrong
        unreadableHash.ExitCode.Should().Be(2, "because an unreadable hash is a broken credential, not a wrong password - exit 1 already means the second");
        (unreadableHash.StandardError + unreadableHash.StandardOutput)
            .Should().Contain("not a password hash", "because the difference between a bad deployment and a bad password is the point");
    }

    static async Task<HttpResponseMessage> PostLoginAsync(HttpClient client, string password, CancellationToken cancellationToken)
    {
        using var content = new StringContent(JsonSerializer.Serialize(new { password }), System.Text.Encoding.UTF8, "application/json");
        return await client.PostAsync(new Uri(client.BaseAddress!, "api/auth/login"), content, cancellationToken);
    }
}
