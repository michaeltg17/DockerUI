using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Xunit;

namespace E2E.Tests.Settings;

/// <summary>
/// End-to-end coverage for the settings file written by an older build, which named cards by bare
/// app name and filed each card's overrides under that name. This build addresses a card by a key
/// that carries its source, and the file is read through the .NET configuration system, whose path
/// separator is ':' - so a card name cannot be a property name, and an old section cannot be read as
/// it stands. The boot has to refuse it and say which section, which entries and what the key has to
/// look like. Reading it silently would drop the hidden cards, the pinned order and the colors
/// without a word, and an operator would only see a dashboard that forgot them.
/// </summary>
[Trait("Scenario", "legacy-card-names")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class LegacyCardNamesScenarioTests(LegacyCardNamesEnvironment environment) : IClassFixture<LegacyCardNamesEnvironment>
{
    [Fact]
    public async Task A_settings_file_that_names_cards_by_app_name_refuses_to_start_and_shows_the_key_grammar()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // When: the boot this settings file causes is waited for
        await environment.WaitUntilDashboardStateAsync("exited", cancellationToken: cancellationToken);

        var logs = await environment.GetDashboardLogTextAsync(cancellationToken);

        // Then: the refusal names each section and the entries it found in it
        // The two per-card sections are named, with the entries the file holds, so the file can be
        // fixed entry by entry: they are maps keyed by card name, where this build writes a list
        // whose entries carry their key.
        logs.Should().Contain("'DockerUI:Apps' section is written as a map keyed by card name ('web-stack')", "because the per-app section is the one an old file carries")
            .And.Contain("'DockerUI:AppSplits'", "because the split section names the stack the same way")
            .And.Contain("'DockerUI:Order' entry 'web-stack'", "because a pinned order of names cannot be matched to a card");

        // And the messages teach the grammar rather than only rejecting the old one.
        // Then: and it teaches the key grammar instead of only rejecting the old one
        logs.Should().Contain("'Docker:<project>'", "because the message shows the key for a compose stack")
            .And.Contain("'Kubernetes:<namespace>:<kind>:<name>'", "because it shows the key for a workload")
            .And.Contain("'Key'", "because it names the member that holds a card key in the current form")
            .And.Contain("Re-create", "because it says how to fix the file");
    }
}
