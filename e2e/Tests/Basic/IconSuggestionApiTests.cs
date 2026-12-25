using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using System.Text.Json;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// The icon suggestion asked at the wire, with no dialog between the question and the answer.
/// </summary>
/// <remarks>
/// <para>
/// A dialog cannot get this wrong in both ways at once: it sends one name and reads one name, so a suggestion
/// that quietly stopped matching would show a person an empty 'Auto' button and nothing else. A client that is
/// not this UI - a script, an agent tool - has no such accident to protect it, and this endpoint's whole contract
/// is the two query values it reads: the title a card would carry, and the container image references a runtime
/// publishes. Those are different access paths into one table (the catalog is keyed by image, so a name is matched
/// against its app ids), and the answer is what a card would show, not a search result.
/// </para>
/// <para>
/// The last case is the one the rename is about. A parameter name this build stopped reading is inert, not
/// deprecated: there is no back-compat layer here, so a client that still sends 'name' or 'image' is answered
/// with no icon rather than with a guess. That is only a fact if something says so, and a dialog that was
/// renamed at the same time can never say it.
/// </para>
/// </remarks>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class IconSuggestionApiTests(BasicEnvironment environment) : IAsyncLifetime
{
    /// <summary>
    /// Starts and ends each test from the settings the environment was brought up with. That
    /// environment is a collection fixture - one dashboard and nine demo stacks for the whole run -
    /// and its settings file is a fixture tracked in git, so a test that changed one and never put it
    /// back would change it for every test that follows. See <see cref="ScenarioStateGuard"/>.
    /// </summary>
    public ValueTask InitializeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    /// <summary>
    /// An app the built-in catalog knows, named the two ways a caller can hold it: the title a person would
    /// type for it, and the image reference its runtime publishes. The scenario adds no icon mappings of its
    /// own, so the answer is the built-in catalog's entry for it.
    /// </summary>
    const string KnownCardName = "Radarr";
    const string KnownContainerImage = "linuxserver/radarr:latest";

    [Fact]
    public async Task A_card_name_and_a_container_image_name_the_same_app_are_suggested_the_same_icon()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        var byCardName = await client.SuggestIconAsync(KnownCardName, [], cancellationToken);
        var byContainerImage = await client.SuggestIconAsync(string.Empty, [KnownContainerImage], cancellationToken);

        var icon = IconPath(byCardName);
        icon.Should().NotBeNull(
            $"because {KnownCardName} is an app the built-in catalog knows, and a card title is matched against its app ids");

        IconPath(byContainerImage).Should().Be(icon,
            "because the two query values are access paths into one image-keyed table: the same app answers the same icon " +
            "however the caller names it");

        var served = await client.GetIconsAsync(cancellationToken);
        served.EnumerateArray().Select(value => value.GetString()).Should().Contain(icon,
            "because the suggestion is a path the icon catalog itself offers - what it suggests, the picker can serve");
    }

    [Fact]
    public async Task A_suggestion_that_matches_nothing_answers_no_icon_and_a_container_image_is_tried_first()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // Nothing matched is an answer, not a failure: an unknown name is a card the catalog has no entry for,
        // and the dialog's 'Auto' button is what that answer is for.
        var none = await client.SuggestIconAsync("no-such-app-anywhere", [], cancellationToken);
        none.GetProperty("icon").ValueKind.Should().Be(JsonValueKind.Null,
            "because a suggestion that matches nothing says so rather than offering the nearest picture it can find");

        // Both kinds sent at once: the image reference decides, which is what a card's own icon chain does too.
        var both = await client.SuggestIconAsync("no-such-app-anywhere", [KnownContainerImage], cancellationToken);
        IconPath(both).Should().NotBeNull(
            "because a caller that sends a container image along with a name it made up still gets the icon that image resolves");
    }

    [Fact]
    public async Task A_suggestion_asked_with_a_parameter_name_this_build_does_not_read_answers_no_icon()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // The names the UI no longer sends. They are not aliases and not deprecated: the endpoint reads
        // 'cardName' and 'containerImage', and everything else in the query is not read at all - the same rule
        // as a settings key this build stopped using, which is inert rather than refused.
        foreach (var legacyQuery in new[] { $"name={KnownCardName}", $"image={KnownContainerImage}" })
        {
            var answer = await client.SuggestIconWithRawQueryAsync(legacyQuery, cancellationToken);

            answer.GetProperty("icon").ValueKind.Should().Be(JsonValueKind.Null,
                $"because {legacyQuery} names no parameter this endpoint reads, and a client that sends the old " +
                "name must not be answered with an icon it did not ask for");
        }
    }

    /// <summary>The suggested path, or null the way the endpoint answers it.</summary>
    static string? IconPath(JsonElement answer) =>
        answer.GetProperty("icon").ValueKind == JsonValueKind.Null ? null : answer.GetProperty("icon").GetString();
}
