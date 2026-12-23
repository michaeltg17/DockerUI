using E2E.Api;
using E2E.Environments;

namespace E2E.Tests.Basic;

/// <summary>
/// Keeps the basic scenario's settings file, and the configuration the running dashboard reads from it,
/// at the state the environment was brought up with.
///
/// <para>
/// That environment is a collection fixture: one dashboard and nine demo stacks for the whole run. Its
/// settings file is a fixture tracked in git, and the dashboard rewrites that file while it runs - the
/// order it was asked to keep, a card's hidden flag, the shortcuts it was given. A test that changed one
/// of those and never put it back, because it failed between the verb and its own cleanup, would change
/// it for every test that follows, and the file those tests then fail on is not the one under review.
/// This runs before and after every test of the basic-scenario classes; when the file is as the run
/// started it, which is the normal case, it costs one read and one string comparison.
/// </para>
///
/// <para>
/// When it is not, the baseline text is written back and the running dashboard is waited for: the app
/// reloads its configuration when the file changes, not on the write, so a restored file is not yet a
/// restored dashboard. The wait compares the settings document the app answers with, which is bound from
/// that same file - its name, its shortcuts, its order and its per-card entries are all in it - so a
/// matching answer means the configuration the next test sees is the one the run started with.
/// </para>
/// </summary>
static class ScenarioStateGuard
{
    /// <summary>How long the running dashboard is given to reload a settings file this guard rewrote.</summary>
    const int ReloadTimeoutSeconds = 60;

    /// <summary>How often the running dashboard is asked whether it has reloaded.</summary>
    const int ReloadPollDelayMs = 500;

    /// <summary>
    /// Returns the settings file to its baseline, waiting for the dashboard to act on a file this guard
    /// rewrote. A scenario that wants a settings change makes it and asserts it; this is the net for the
    /// case where the test never got the chance to undo it.
    /// </summary>
    internal static async ValueTask ResetAsync(BasicEnvironment environment, CancellationToken cancellationToken)
    {
        if (string.Equals(
            await environment.ReadSettingsAsync(cancellationToken).ConfigureAwait(false),
            environment.BaselineSettingsText,
            StringComparison.Ordinal))
        {
            return;
        }

        await environment.WriteSettingsAsync(environment.BaselineSettingsText, cancellationToken)
            .ConfigureAwait(false);
        await WaitUntilBaselineIsAnsweredAsync(environment, cancellationToken).ConfigureAwait(false);
    }

    static async Task WaitUntilBaselineIsAnsweredAsync(BasicEnvironment environment, CancellationToken cancellationToken)
    {
        using var client = new ScenarioApiClient(environment);
        var deadline = DateTime.UtcNow.AddSeconds(ReloadTimeoutSeconds);
        var lastAnswer = string.Empty;

        while (true)
        {
            lastAnswer = (await client.GetSettingsAsync(cancellationToken).ConfigureAwait(false))
                .GetRawText();

            if (string.Equals(lastAnswer, environment.BaselineSettingsAnswer, StringComparison.Ordinal))
                return;

            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException(
                    $"The dashboard never went back to the settings the run started with. Last answer: {lastAnswer}");
            }

            await Task.Delay(ReloadPollDelayMs, cancellationToken).ConfigureAwait(false);
        }
    }
}
