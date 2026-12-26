using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using System.Text.Json;
using Xunit;

namespace E2E.Tests.Lan;

/// <summary>
/// The LAN endpoints asked directly. A scan is a job the dashboard owns, so the boundary that matters here
/// is not a response body: it is that a request which cannot be a scan never became one.
/// </summary>
/// <remarks>
/// The browser reaches these paths through a dialog that already knows the subnet the settings offer, so
/// what a script sending its own range gets - a 400 that names the range it sent and shows the form a CIDR
/// takes - is asserted nowhere else. The negative half is the point: a refused start leaves the snapshot
/// idle, and a card the dashboard never discovered stays undiscovered.
/// </remarks>
[Trait("Scenario", "lan")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class LanApiTests(LanEnvironment environment) : IClassFixture<LanEnvironment>
{
    /// <summary>The subnet this scenario's settings offer; a refused scan must leave that setting alone.</summary>
    const string OfferedSubnet = "10.140.0.0/28";

    // The bounds the API states in its own answers, written out here because a test that repeats them is
    // pinning the contract a client sees - raising a bound in the app is a change these cases must notice.
    const string ExampleSubnet = "192.168.1.0/24";
    const int LowestPort = 1;
    const int HighestPort = 65535;

    /// <summary>The widest range this build will sweep; anything wider is refused rather than left to run.</summary>
    const int WidestPrefix = 8;

    [Fact]
    public async Task Reading_the_scan_does_not_start_one()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // When: the scan's own state is asked for
        var snapshot = await client.GetLanScanAsync(cancellationToken);

        // Then: it answers idle, with no range and no rows
        snapshot.GetProperty("stage").GetString().Should().Be("idle",
            "because nothing has asked this dashboard to look at its network yet");
        snapshot.GetProperty("options").ValueKind.Should().Be(JsonValueKind.Null,
            "because an idle dashboard has no scan whose range it could report");
        snapshot.GetProperty("rows").GetArrayLength().Should().Be(0,
            "because a scan that never ran found nothing to list");
    }

    /// <summary>
    /// A range that is not a range: the answer repeats what was sent, says it is not a CIDR, and shows the
    /// form that would be one. Anything else leaves a script guessing which part of its string was wrong.
    /// </summary>
    [Theory]
    [InlineData("not-a-subnet")]
    [InlineData("10.140.0.0/33")]
    [InlineData("10.140.0")]
    public async Task A_subnet_that_is_not_a_CIDR_range_is_answered_with_the_shape_that_is(string subnet)
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // When: a scan is started with that subnet
        using var response = await client.StartLanScanAsync($$"""{ "subnet": "{{subnet}}" }""", cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: the answer repeats the range and shows the form a valid one takes
        problem.Status.Should().Be(400);
        problem.ContentType.Should().Be("application/problem+json");
        problem.Detail.Should().Be(
            $"The subnet '{subnet}' is not a valid CIDR range, e.g. '{ExampleSubnet}'.");
        problem.Instance.Should().Be("/api/lan/scan");

        // Then: and no scan started
        await NothingStartedAsync(client, subnet, cancellationToken);
    }

    /// <summary>
    /// A range that parses but is too wide to sweep. This one needs its own answer: the request is
    /// well-formed, so the CIDR hint above would send the caller off to fix a typo that is not there.
    /// </summary>
    [Fact]
    public async Task A_subnet_wider_than_this_build_sweeps_names_the_limit()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // When: a scan is started with that range
        using var response = await client.StartLanScanAsync("""{ "subnet": "10.0.0.0/4" }""", cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: the answer names the widest range this build will sweep
        problem.Status.Should().Be(400);
        problem.ContentType.Should().Be("application/problem+json");
        problem.Detail.Should().Be(
            $"The subnet '10.0.0.0/4' is wider than /{WidestPrefix}; name a smaller range.");

        // Then: and no scan started
        await NothingStartedAsync(client, "10.0.0.0/4", cancellationToken);
    }

    /// <summary>
    /// A port outside the range a probe could ever use. The bounds are the app's own and the answer repeats
    /// them, which is what makes a hand-written request correctable rather than merely rejected.
    /// </summary>
    [Theory]
    [InlineData("""{ "ports": { "from": 0, "to": 1024 } }""", "first")]
    [InlineData("""{ "ports": { "from": 65536, "to": 65536 } }""", "first")]
    [InlineData("""{ "ports": { "from": 80, "to": 70000 } }""", "last")]
    public async Task A_port_outside_the_range_a_probe_could_use_names_that_bound(string body, string whichBound)
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // When: a scan is started with that port range
        using var response = await client.StartLanScanAsync(body, cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: the answer repeats the bound that was broken
        problem.Status.Should().Be(400);
        problem.ContentType.Should().Be("application/problem+json");
        problem.Detail.Should().Be($"The {whichBound} port of a scan must be between {LowestPort} and {HighestPort}.",
            "because the answer repeats the bound the caller broke, so its own numbers can be corrected");

        // Then: and no scan started
        await NothingStartedAsync(client, null, cancellationToken);
    }

    [Fact]
    public async Task A_port_range_that_runs_backwards_says_so()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // When: a scan is started with that port range
        using var response = await client.StartLanScanAsync("""{ "ports": { "from": 8080, "to": 80 } }""", cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: the answer says the range runs backwards
        problem.Status.Should().Be(400);
        problem.ContentType.Should().Be("application/problem+json");
        problem.Detail.Should().Be("The first port of a scan cannot be above its last.");

        // Then: and no scan started
        await NothingStartedAsync(client, null, cancellationToken);
    }

    /// <summary>
    /// Re-fetching what one discovered card's page shows, for a card this dashboard never discovered. A
    /// discovered card has a record in the state file; an address nobody added has nothing to re-read, and
    /// the answer says so about the card rather than about the network.
    /// </summary>
    [Theory]
    [InlineData("Lan:10.140.0.5:80")]
    [InlineData("Shortcut:E2E NAS")]
    public async Task Rescanning_a_card_the_scan_never_found_is_a_404_about_that_card(string cardKey)
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // When: that card is asked to be re-read
        using var response = await client.RescanLanCardAsync(cardKey, cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: the 404 is about the card, not about the network
        problem.Status.Should().Be(404);
        problem.ContentType.Should().Be("application/problem+json");
        problem.Detail.Should().Be($"The app '{cardKey}' was not found.");
        problem.Instance.Should().Be("/api/lan/rescan");

        // Then: and the state file gained no record
        var state = await environment.ReadAppStateAsync(cancellationToken);

        if (state is null)
            return;

        using var document = JsonDocument.Parse(state);
        ScenarioSettingsJson.Records(document.RootElement, "LanCards")
            .Should().BeEmpty("because a card nobody discovered gained no record in the state file");
    }

    [Fact]
    public async Task A_card_key_that_cannot_name_a_card_is_refused_before_the_network_is_asked()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // When: a card re-read is asked with a bare app name
        using var response = await client.RescanLanCardAsync("web-stack", cancellationToken);
        var problem = await ScenarioApiClient.ReadProblemAsync(response, cancellationToken);

        // Then: it is refused as a key that cannot exist, before the network is asked
        problem.Status.Should().Be(400, "because 'web-stack' is an app name, and a discovered card is keyed by its endpoint");
        problem.ContentType.Should().Be("application/problem+json");
        problem.Detail.Should().Contain("not a card key");
    }

    [Fact]
    public async Task Stopping_a_scan_that_is_not_running_answers_the_state_and_is_not_an_error()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // When: a scan is asked to be stopped while none is running
        // 'Stop' is a button in the dialog, and a person can press it after the scan finished on its own.
        // The honest answer is the state as it stands, not an error for having asked.
        using var response = await client.CancelLanScanAsync(cancellationToken);
        // Then: the answer is the state as it stands, not an error for having asked
        response.IsSuccessStatusCode.Should().BeTrue("because a scan that is not running has nothing to stop");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        document.RootElement.GetProperty("stage").GetString().Should().Be("idle",
            "because the answer is the same snapshot the dialog is already showing");

        // Then: and no scan started
        await NothingStartedAsync(client, null, cancellationToken);
    }

    [Fact]
    public async Task Asking_for_a_card_from_a_row_no_scan_found_adds_nothing()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new ScenarioApiClient(environment);

        // When: a card is asked for from a row no scan ever found
        // The keys of a scan live only in the process, so a second submit - or a hand-written one - names
        // rows that are not there. That is not a caller's mistake to punish: nothing is added, and the
        // answer says which rows became cards, which is none of them.
        using var response = await client.AddLanCardsAsync(
            """{"keys":["Lan:10.99.99.99:8080"],"hidden":false}""", cancellationToken);
        // Then: the request is accepted and names no card it made
        response.IsSuccessStatusCode.Should().BeTrue(
            "because a repeated submit is harmless rather than wrong");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        document.RootElement.GetProperty("keys").GetArrayLength().Should().Be(0,
            "because the answer lists the rows that became cards");

        // Then: and the state file gained no record
        var state = await environment.ReadAppStateAsync(cancellationToken);

        if (state is null)
            return;

        using var stateDocument = JsonDocument.Parse(state);
        ScenarioSettingsJson.Records(stateDocument.RootElement, "LanCards")
            .Should().BeEmpty("because a row no scan reached gained no record in the state file");
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// The claim a refused scan has to make: the job the dashboard owns is still the one it was asked for,
    /// which for this fixture means no scan at all, and the subnet the settings offer is still the one in
    /// the file rather than whatever a caller just tried.
    /// </summary>
    static async Task NothingStartedAsync(ScenarioApiClient client, string? subnet, CancellationToken cancellationToken)
    {
        var snapshot = await client.GetLanScanAsync(cancellationToken);

        snapshot.GetProperty("stage").GetString().Should().Be("idle",
            "because a scan that was refused never started");
        snapshot.GetProperty("options").ValueKind.Should().Be(JsonValueKind.Null,
            "because the range of a scan that never ran is not a fact about anything");
        snapshot.GetProperty("rows").GetArrayLength().Should().Be(0);

        if (subnet is not null)
        {
            var settings = await client.GetSettingsAsync(cancellationToken);
            settings.GetProperty("lan").GetProperty("subnet").GetString().Should().Be(OfferedSubnet,
                $"because '{subnet}' was refused, not adopted");
        }
    }
}
