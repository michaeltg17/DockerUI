using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Xunit;

namespace E2E.Tests.Settings;

/// <summary>
/// End-to-end coverage for a settings file that is shaped correctly (every per-card section is a list)
/// but whose entries are wrong: an entry naming no card, a card named by its app name instead of its
/// key, two entries for one card, a hue out of range, an empty service name. Every one of those is a
/// setting the dashboard would otherwise read as nothing or apply to the wrong card, so the boot refuses
/// the file and each message says which entry is wrong and what to write instead. One scenario holds
/// them all because they are the same failure - a hand-edited file - and one boot shows every message.
/// </summary>
[Trait("Scenario", "broken-card-settings")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class BrokenCardSettingsScenarioTests(BrokenCardSettingsEnvironment environment) : IClassFixture<BrokenCardSettingsEnvironment>
{
    [Fact]
    public async Task A_settings_file_with_bad_card_entries_refuses_to_start_and_names_each_entry()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // When: the boot this settings file causes is waited for
        await environment.WaitUntilDashboardStateAsync("exited", cancellationToken: cancellationToken);

        var logs = await environment.GetDashboardLogTextAsync(cancellationToken);

        // Then: an entry that names no card is named
        // An entry with no key at all: nothing in it says which card it belongs to, and reading it
        // as an empty settings section would drop a hidden card without a word.
        logs.Should().Contain("'DockerUI:Apps' section has an entry with no 'Key' value",
            "because an entry that names no card cannot be applied to one");

        // Then: an entry named by app name instead of a card key is named, in each list
        // A card named by its app name - the shape this build replaced - and the same for the two
        // lists that hold keys as plain values. Each names the offending entry so the file can be
        // fixed line by line.
        logs.Should().Contain("'DockerUI:Apps' entry 'watchyourlan' is an app name, not a card key",
                "because a bare name is not an identity")
            .And.Contain("'DockerUI:Order' entry 'solo-stack' is an app name, not a card key",
                "because a pinned order of names cannot be matched to a card");

        // Then: qualified entries with a malformed source-specific shape are refused in both lists
        // A Docker key with three colon segments names no stack or service, and a Kubernetes key
        // with an empty workload name names no workload; both lists reject them rather than persisting
        // a key no card can ever match.
        logs.Should().Contain("'DockerUI:Apps' entry 'Docker:a:b:c' is not a valid card key",
                "because a qualified Docker key with too many parts names no card")
            .And.Contain("'DockerUI:Order' entry 'Kubernetes:default:Deployment:' is not a valid card key",
                "because a Kubernetes key with an empty name part names no workload");

        // Then: a card named twice is named
        // Two entries for one card make that card's settings depend on the order of the file.
        logs.Should().Contain("names the card 'Docker:web-stack' more than once",
            "because a duplicated entry leaves the card's settings ambiguous");

        // Then: the split section is read the same way and says the same
        // The split section is read the same way: it names a stack by its card key, and an entry
        // without one describes no stack.
        logs.Should().Contain("'DockerUI:AppSplits' entries name the stack with a 'Key' value",
                "because a split entry without a key belongs to no stack")
            .And.Contain("'DockerUI:AppSplits' section names a stack by its card key, not by project name: 'web-stack'",
                "because the stack half of that key is 'Docker:<project>'");

        // Then: a value out of range is refused with the range rather than dropped
        // A value that is out of range or empty is refused with the range, not dropped.
        logs.Should().Contain("'Apps:watchyourlan:Color' setting must be between 0 and 359",
                "because a hue outside the color wheel is a typo, not a preference")
            .And.Contain("'AppSplits:web-stack' list must not contain empty service names",
                "because an empty service name matches no service");

        // Then: and each message teaches the grammar instead of only rejecting what was written
        // And every one of them teaches the grammar rather than only rejecting what was written.
        logs.Should().Contain("'Docker:<project>'", "because the message shows the key for a compose stack")
            .And.Contain("'Kubernetes:<namespace>:<kind>:<name>'", "because it shows the key for a workload")
            .And.Contain("Re-create", "because it says how to fix the file");
    }
}
