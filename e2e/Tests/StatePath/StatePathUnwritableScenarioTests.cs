using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Xunit;

namespace E2E.Tests.StatePath;

/// <summary>
/// End-to-end coverage for a state directory that cannot be written. The files kept there are the
/// session key ring and the app state: read as optional, a deployment with an unwritable one would
/// come up healthy and quietly keep nothing - every sign-in would end at the next restart, and the
/// badges and discovered cards would start over. So the boot refuses, and names the path, the
/// setting that chose it and what to do about it.
/// </summary>
[Trait("Scenario", "state-path-unwritable")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class StatePathUnwritableScenarioTests(StatePathUnwritableEnvironment environment) : IClassFixture<StatePathUnwritableEnvironment>
{
    [Fact]
    public async Task An_unwritable_state_directory_fails_the_boot_and_names_the_path()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // When: the boot whose state directory cannot be written is waited for
        await environment.WaitUntilDashboardStateAsync("exited", cancellationToken: cancellationToken);

        var logs = await environment.GetDashboardLogTextAsync(cancellationToken);

        // Then: the refusal names the path, the setting, what would be lost and the fix
        logs.Should().Contain("The state directory '/state' ('DockerUI:DataPath') is not writable",
                "because the path and the setting that chose it are both needed to fix this")
            .And.Contain("the session keys and the app state are written there",
                "because the message says what would have been lost")
            .And.Contain("mount it read-write for uid 1000",
                "because the fix is the mount or the ownership, and the dashboard's user is named");
    }
}
