using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Xunit;

namespace E2E.Tests.StatePath;

/// <summary>
/// End-to-end coverage for the state directory being configured twice: the settings file names one
/// directory, the environment names another. Which value wins is a detail of the configuration
/// system, and the mount that satisfies the result is not visible in either place, so a deployment
/// can end up writing its state somewhere nobody intended - and notice only when a recreate drops
/// it. The boot refuses the pair instead, the same rule 'BaseUrl' follows.
/// </summary>
[Trait("Scenario", "state-path-conflict")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class StatePathConflictScenarioTests(StatePathConflictEnvironment environment) : IClassFixture<StatePathConflictEnvironment>
{
    [Fact]
    public async Task A_state_directory_set_in_the_file_and_the_environment_is_refused_with_both_named()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // When: the boot that names a state directory twice is waited for
        await environment.WaitUntilDashboardStateAsync("exited", cancellationToken: cancellationToken);

        var logs = await environment.GetDashboardLogTextAsync(cancellationToken);

        // Then: the refusal names both places and what they were deciding
        logs.Should().Contain("The 'DataPath' setting is set in the settings file and as an environment variable",
                "because the ambiguity, not either value, is the fault")
            .And.Contain("DockerUI__DataPath",
                "because the message names the environment form it found, so the operator knows which half to delete")
            .And.Contain("session keys and the app state",
                "because the message says what those two values are deciding");
    }
}
