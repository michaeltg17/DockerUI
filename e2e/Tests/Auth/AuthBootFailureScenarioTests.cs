using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Xunit;

namespace E2E.Tests.Auth;

/// <summary>
/// End-to-end tests for the <c>DockerUI:Auth</c> configurations that must refuse to start. A
/// dashboard whose credential is missing, contradicted or too cheap is a deployment error, and the
/// only place an operator can learn about it is the boot log - so each case has to fail the boot
/// and name the setting or the file, never come up open or half-configured.
/// </summary>
[Trait("Scenario", "auth-open-with-credential")]
[Trait("Scenario", "auth-without-credential")]
[Trait("Scenario", "auth-weak-hash")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class AuthBootFailureScenarioTests(
    AuthOpenWithCredentialEnvironment openWithCredential,
    AuthWithoutCredentialEnvironment withoutCredential,
    AuthWeakHashEnvironment weakHash)
    : IClassFixture<AuthOpenWithCredentialEnvironment>, IClassFixture<AuthWithoutCredentialEnvironment>, IClassFixture<AuthWeakHashEnvironment>
{
    [Fact]
    public async Task An_open_mode_next_to_a_credential_refuses_to_start_and_says_which_two_knobs_disagree()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // When: the boot those settings cause is waited for
        await openWithCredential.WaitUntilDashboardStateAsync("exited", cancellationToken: cancellationToken);

        var logs = await openWithCredential.GetDashboardLogTextAsync(cancellationToken);

        // Then: the boot log names the two settings that disagree
        logs.Should().Contain("The 'Auth:Mode' setting is 'Open' but a credential is supplied",
                "because a half-finished edit must not resolve into an open dashboard")
            .And.Contain("'Auth:PasswordHashFile'", "because the message names the setting to remove")
            .And.Contain("Set the mode to 'Password' or remove the credential", "because the message says how to fix it");
    }

    [Fact]
    public async Task A_password_mode_without_a_credential_refuses_to_start_rather_than_opening_the_door()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // When: the boot without a credential is waited for
        await withoutCredential.WaitUntilDashboardStateAsync("exited", cancellationToken: cancellationToken);

        var logs = await withoutCredential.GetDashboardLogTextAsync(cancellationToken);

        // Then: the refusal says no credential is supplied and what to write
        logs.Should().Contain("but no credential is supplied",
                "because a missing or half-written Auth section is not an open door")
            .And.Contain("'Auth:PasswordHashFile'", "because a message that names one setting cannot be ambiguous " +
                "about what to write - and because a settings file left with the credential setting this build " +
                "stopped reading reaches this same refusal: the old key is not read, and the message says what to " +
                "write instead rather than pretending it still means something")
            .And.Contain("--hash-password", "because the message names the verb that produces the hash it asks for");
    }

    [Fact]
    public async Task A_hash_below_the_accepted_work_factor_refuses_to_start_and_names_the_file()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // When: the boot with the weak hash is waited for
        await weakHash.WaitUntilDashboardStateAsync("exited", cancellationToken: cancellationToken);

        var logs = await weakHash.GetDashboardLogTextAsync(cancellationToken);

        // Then: the failure names the credential file and the work factor it rejected
        logs.Should().Contain("/run/secrets/dashboard-hash", "because the failure names the file it read")
            .And.Contain("does not hold a password hash this build can verify", "because the file, not the setting, is what is wrong")
            .And.Contain("m=4096", "because the rejected work factor is quoted back rather than hidden");
    }
}
