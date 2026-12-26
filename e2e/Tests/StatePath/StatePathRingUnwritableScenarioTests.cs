using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Xunit;

namespace E2E.Tests.StatePath;

/// <summary>
/// End-to-end coverage for a deployment whose state directory can be written and whose key ring
/// inside it cannot. The settings file is writable, the state directory's own probe passes, and the
/// one directory that must hold a signing key is mounted read-only - which is what a subPath mount
/// or a directory created by another user looks like. Nothing about that deployment fails where a
/// person would see it: data protection answers a key it cannot store with a log line, the app
/// starts, the dashboard works, and every session ends at the next restart. So the boot is what
/// refuses, and it names the directory that is the problem rather than the state directory beside
/// it, which is fine.
///
/// Why this is the shape the test takes: the configuration that first showed the bug - a read-only
/// container root with a writable state volume - cannot run here, because the dashboard is started
/// under dotnet-coverage and that collector writes its own session state through /tmp. Measured by
/// hand instead, against the published image and this tree: same read-only root, same volume, and
/// the ring holds 'total 0' there but a 'key-*.xml' here. What this scenario can pin is the half
/// that a suite must not lose - that a ring which cannot hold a key stops the boot, naming the
/// ring and not the state directory that is fine beside it.
/// </summary>
[Trait("Scenario", "state-path-ring-unwritable")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class StatePathRingUnwritableScenarioTests(StatePathRingUnwritableEnvironment environment) : IClassFixture<StatePathRingUnwritableEnvironment>
{
    /// <summary>The ring under the state directory this scenario's settings name.</summary>
    const string KeyRingDirectory = "/var/lib/dockerui/data-protection";

    [Fact]
    public async Task A_key_ring_that_cannot_hold_a_key_fails_the_boot_and_names_that_directory()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // When: the boot whose key ring cannot be written is waited for
        await environment.WaitUntilDashboardStateAsync("exited", cancellationToken: cancellationToken);

        var logs = await environment.GetDashboardLogTextAsync(cancellationToken);

        // Then: the refusal names the ring, what it holds and the uid that needs it
        logs.Should().Contain($"The session key ring directory '{KeyRingDirectory}' is not writable",
                "because the state directory next to it is writable, so a message about the state " +
                "directory would send the operator to the wrong mount")
            .And.Contain("The keys that sign a session cookie are stored in it",
                "because an empty ring is invisible until someone wonders why nobody stays signed in")
            .And.Contain("must be writable for uid 1000",
                "because the fix is the mount or the ownership, and the dashboard's user is named");
    }
}
