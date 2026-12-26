using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// The guard that keeps the shared basic environment at the state the run started with.
///
/// <para>
/// Every class in this folder depends on <see cref="ScenarioStateGuard"/> and no ordinary test asserts
/// it, because a guard that only runs between tests is invisible to them - so the one case it exists for
/// is aimed at here directly: a test that changed a setting and never put it back. The change is made
/// through the API rather than by writing the file, because that is the drift a real test produces (the
/// dashboard persists its own settings file) and it is a change the running app has certainly read.
/// </para>
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class ScenarioStateGuardTests(BasicEnvironment environment) : IAsyncLifetime
{
    /// <summary>The name of the shortcut this test adds and deliberately does not remove.</summary>
    const string LeftoverShortcutName = "Guard Leftover";

    public ValueTask InitializeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    /// <summary>
    /// The guard's two halves, in order: it notices the file is not the baseline and writes the baseline
    /// back, and it waits for the running dashboard to act on that file. The second half is the one that
    /// cannot be assumed - the app reloads its configuration when the file changes, not when it is
    /// written - so the shortcut is asked for by name as well as the file compared by text.
    /// </summary>
    [Fact]
    public async Task A_setting_a_test_left_behind_is_gone_before_the_next_test_starts()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // When: a shortcut is added and deliberately never removed
        using (var created = await client.CreateShortcutAsync(
            $$"""{ "name": "{{LeftoverShortcutName}}", "url": "https://example.com/guard-leftover" }""",
            cancellationToken))
        {
            created.EnsureSuccessStatusCode();
        }

        // Then: the settings file has drifted from the baseline
        (await environment.ReadSettingsAsync(cancellationToken))
            .Should().NotBe(environment.BaselineSettingsText,
                "because a shortcut the dashboard was asked to add is written into the settings file");

        // When: the guard runs, as it does before the next test
        await ScenarioStateGuard.ResetAsync(environment, cancellationToken);

        // Then: the file is back to the baseline text
        (await environment.ReadSettingsAsync(cancellationToken))
            .Should().Be(environment.BaselineSettingsText,
                "because the file is returned to the text the environment was brought up with");

        // Then: the running dashboard no longer knows the shortcut
        (await client.GetShortcutsAsync(cancellationToken))
            .EnumerateArray()
            .Select(shortcut => shortcut.GetProperty("name").GetString())
            .Should().NotContain(LeftoverShortcutName,
                "because the running dashboard was waited for, not only the file rewritten");

        // Then: and the settings answer the next test reads is the baseline
        (await client.GetSettingsAsync(cancellationToken)).GetRawText()
            .Should().Be(environment.BaselineSettingsAnswer,
                "because the settings document the next test reads is the one this run started with");
    }
}
