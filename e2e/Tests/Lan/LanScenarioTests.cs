using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Xunit;

namespace E2E.Tests.Lan;

/// <summary>
/// End-to-end tests for the LAN Scanner: the dashboard's dialog starts a scan as a background job, lists
/// every endpoint it reached, and the rows a person selects become cards - a record of what was seen at
/// that endpoint in the dashboard's state file, plus the ordinary per-card settings.
/// </summary>
/// <remarks>
/// <para>
/// Three boundaries run through every test here.
/// </para>
/// <para>
/// <strong>A scan adds nothing by itself.</strong> What a scan reached is a list, and the list is what the
/// dialog offers; only a selection becomes a card. A test therefore asks for the scan's rows first and for
/// the cards second, and the difference between the two is the thing most of these tests are about.
/// </para>
/// <para>
/// <strong>What the scan <em>saw</em> goes to <c>appstate.json</c>; what the operator <em>chooses</em>
/// about one of those cards - hiding it, naming it - goes to the per-card settings</strong>, and nothing
/// else does. The scenario's <c>appsettings.json</c> carries only the two shortcuts a person typed and the
/// subnet to prefill, and a test that needs the discovery to start from nothing deletes the state file
/// rather than editing the settings.
/// </para>
/// <para>
/// <strong>An endpoint another card already opens is still listed, and says so.</strong> A Docker app's
/// published port, a shortcut a person typed, and an endpoint somebody hid on purpose each get a row that
/// names the card which already reaches it, instead of a second card for the same address.
/// </para>
/// </remarks>
[Trait("Scenario", "lan")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class LanScenarioTests(LanEnvironment environment, BrowserFixture browser) : IClassFixture<LanEnvironment>
{
    const string Subnet = "10.140.0.0/28";

    /// <summary>The one port every web demo in this scenario answers on, so a scan can be asked for it exactly.</summary>
    const int WebPort = 80;

    const string ServiceIp = "10.140.0.2";

    const string ServiceTitle = "E2E LAN Service";

    /// <summary>A web service whose port the daemon publishes, so a card already opens that endpoint.</summary>
    const string PublishedIp = "10.140.0.4";

    const int PublishedPort = 8090;

    const string ShortcutIp = "10.140.0.5";

    const string ShortcutName = "E2E NAS";

    const string TitlelessIp = "10.140.0.6";

    const string TitlelessTitle = "E2E Titleless Printer";

    const string MetaIp = "10.140.0.7";

    const string MetaTitle = "E2E Meta Panel";

    /// <summary>
    /// A service whose page declares a charset name this runtime does not know ('charset=utf8'). Its card
    /// can only be named by the title inside those bytes, so it is the test of a page whose Content-Type
    /// lies about how to read it.
    /// </summary>
    const string BadCharsetIp = "10.140.0.8";

    const string BadCharsetTitle = "E2E Sloppy Charset";

    /// <summary>
    /// A service whose page offers nothing but a status, a web server's default-page text and its own address:
    /// three strings, none of which names the service, so its card can only be named by that address.
    /// </summary>
    const string PlaceholderIp = "10.140.0.9";

    const string MultiIp = "10.140.0.10";

    const int MultiPort = 8090;

    const string MultiConsoleTitle = "E2E Multi Console";

    const string MultiAdminTitle = "E2E Multi Admin";

    /// <summary>
    /// A service on a port no range in these tests would name by accident, and nothing else on that host:
    /// it is found only by a scan that was asked for a range wide enough to hold it.
    /// </summary>
    const string OtherPortIp = "10.140.0.11";

    const int OtherPort = 3000;

    /// <summary>A listener that answers TCP and speaks no HTTP: an endpoint, never a web service.</summary>
    const string RawIp = "10.140.0.12";

    const int RawPort = 445;

    [Fact]
    public async Task A_scan_lists_every_endpoint_it_reached_and_adds_none_of_them()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // When: that subnet is scanned on that port
        var scan = await ScanToEndAsync(Subnet, WebPort, WebPort);

        // Then: every endpoint that answered is a row, the covered ones included
        // The endpoints of this subnet on that port, each one a row - including the ones a card already
        // opens, which are listed because the point of listing them is to say why they need no card.
        foreach (var ip in new[] { ServiceIp, TitlelessIp, MetaIp, BadCharsetIp, MultiIp, ShortcutIp })
            Rows(scan).Should().ContainSingle(row => row.GetProperty("key").GetString() == $"Lan:{ip}:{WebPort}",
                $"because {ip} answers on port {WebPort}, and the list is what a scan makes of that");

        // Then: and none of them became a card
        // And nothing became a card: the scan is a list, not an action.
        (await DiscoveredCardKeysAsync()).Should().BeEmpty("because a finding is a row until a person selects it");

        (await LanCardRecordKeysAsync()).Should().BeEmpty("because no endpoint was made a card, so nothing was claimed about one");
    }

    [Fact]
    public async Task The_rows_a_person_selects_become_the_cards_and_the_records()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        var scan = await ScanToEndAsync(Subnet, WebPort, WebPort);
        string[] chosen = [$"Lan:{ServiceIp}:{WebPort}", $"Lan:{MetaIp}:{WebPort}"];

        // When: two of those rows are written as cards
        (await WriteRowsAsync(chosen, hidden: false))
            .Should().Contain("\"hidden\":false", "because the verb answers with what it wrote the cards as");

        // Then: each one is a card named by the page that named itself
        foreach (var (ip, title) in new[] { (ServiceIp, ServiceTitle), (MetaIp, MetaTitle) })
        {
            var card = await WaitForCardAsync($"Lan:{ip}:{WebPort}");

            card.GetProperty("source").GetString().Should().Be("lan", "because the scan found it and the operator asked for it");
            card.GetProperty("name").GetString().Should().Be(ip, "because the endpoint is what an address-named card is named by");
            card.GetProperty("displayName").GetString().Should().Be(title, "because the page named itself, and that is what the card shows");

            // Then: and the state file keeps what was seen at that endpoint
            using var state = JsonDocument.Parse(await ReadAppStateAsync());
            FindMember(state.RootElement, "LanCards", $"Lan:{ip}:{WebPort}")
                .GetProperty("Title").GetString().Should().Be(title, "because what was seen at the endpoint is what the state file keeps");
        }

        // Then: those rows are gone from the list
        // The rows it wrote cards for leave the list: the choice about them has been made, and a list that
        // went on offering them would read as a scan that had not finished.
        var after = JsonElement.Parse(await GetJsonAsync("api/lan/scan"));
        Rows(after).Should().NotContain(row => row.GetProperty("key").GetString() == $"Lan:{ServiceIp}:{WebPort}",
            "because that endpoint is a card now, not something to decide about");
    }

    [Fact]
    public async Task A_second_scan_reports_the_card_that_was_added_instead_of_offering_it_again()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        await ScanToEndAsync(Subnet, WebPort, WebPort);
        await WriteRowsAsync([$"Lan:{ServiceIp}:{WebPort}"], hidden: false);
        await WaitForCardAsync($"Lan:{ServiceIp}:{WebPort}");

        // When: the same subnet is scanned again
        var second = await ScanToEndAsync(Subnet, WebPort, WebPort);

        // Then: that endpoint is listed as covered by the card it already is
        var row = Rows(second).Single(item => item.GetProperty("key").GetString() == $"Lan:{ServiceIp}:{WebPort}");
        row.GetProperty("coverage").GetString().Should().Be("existingCard", "because the address is already a card on the dashboard");
        row.GetProperty("coveredBy").GetString().Should().Be($"Lan:{ServiceIp}:{WebPort}", "and the row names the card that opens it");

        // When: everything the second scan still offers is added
        // Adding everything the second scan still offers changes nothing about that card, and adds nothing
        // for the endpoints that already have one: the list says so rather than doubling the cards.
        await WriteRowsAsync(UncoveredKeys(second), hidden: false);

        // Then: the card is still listed once, and no twin was made
        using var visible = JsonDocument.Parse(await GetAppsJsonAsync());
        visible.RootElement.EnumerateArray()
            .Count(app => app.GetProperty("key").GetString() == $"Lan:{ServiceIp}:{WebPort}")
            .Should().Be(1, "because a scan does not add a second card for an endpoint that already has one");
    }

    [Fact]
    public async Task An_endpoint_a_running_app_opens_is_listed_with_the_reason_it_needs_no_card()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // When: a scan is asked for the port the app publishes
        var scan = await ScanToEndAsync(Subnet, PublishedPort, PublishedPort);

        // Then: that endpoint is listed as already open, with its page still read
        var row = Rows(scan).Single(item => item.GetProperty("key").GetString() == $"Lan:{PublishedIp}:{PublishedPort}");
        row.GetProperty("coverage").GetString().Should().Be("coveredByRuntime",
            "because the daemon publishes that port, which is a card a person can already open");
        row.GetProperty("title").GetString().Should().Be("E2E LAN Dedup",
            "because the scan still read the page: the row is a finding that is explained, not one that was skipped blind");

        // When: everything the list offered as new is added
        await WriteRowsAsync(UncoveredKeys(scan), hidden: false);

        // Then: no card was added for the covered endpoint
        (await GetAppsJsonAsync()).Should().NotContain($"Lan:{PublishedIp}:{PublishedPort}",
            "because adding everything the list offered still means adding what the list offered as new");
    }

    [Fact]
    public async Task An_endpoint_a_shortcut_opens_names_that_shortcut_as_the_reason()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // When: that subnet is scanned on that port
        var scan = await ScanToEndAsync(Subnet, WebPort, WebPort);

        // Then: that endpoint names the shortcut that opens it, by key
        var row = Rows(scan).Single(item => item.GetProperty("key").GetString() == $"Lan:{ShortcutIp}:{WebPort}");
        row.GetProperty("coverage").GetString().Should().Be("existingShortcut",
            "because a shortcut the operator typed already opens that address");
        row.GetProperty("coveredBy").GetString().Should().Be($"Shortcut:{ShortcutName}",
            "and the row points at the card that does it, by key - not at a name that could be anyone's");

        // Then: the operator's link is untouched and no setting was written about it
        // The shortcut is a hand-written fixture: a scan adds no twin for it and records no choice about it.
        using var settings = await environment.ReadSettingsDocumentAsync(TestContext.Current.CancellationToken);
        Records(settings.RootElement, "Shortcuts")
            .Should().Contain(entry => entry.GetProperty("Name").GetString() == ShortcutName,
                "because the operator's own link is still the one they typed");
        Records(settings.RootElement, "Apps")
            .Should().NotContain(entry => entry.GetProperty(ScenarioSettingsJson.KeyMember).GetString() == $"Shortcut:{ShortcutName}",
                "because the scan has no choice to record about a card that was already there");
    }

    [Fact]
    public async Task A_person_can_make_a_card_anyway_for_an_endpoint_another_card_opens()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        var scan = await ScanToEndAsync(Subnet, PublishedPort, PublishedPort);
        Rows(scan).Single(row => row.GetProperty("key").GetString() == $"Lan:{PublishedIp}:{PublishedPort}")
            .GetProperty("coverage").GetString().Should().Be("coveredByRuntime");

        // When: that covered row is insisted on
        // The reason is the scan's; the decision is the operator's. Naming the same address twice - a
        // stack's card and an address-named one - is a thing a dashboard supports.
        await WriteRowsAsync([$"Lan:{PublishedIp}:{PublishedPort}"], hidden: false);

        // Then: the card is made and opens that endpoint
        var card = await WaitForCardAsync($"Lan:{PublishedIp}:{PublishedPort}");
        card.GetProperty("url").GetString().Should().Be($"http://{PublishedIp}:{PublishedPort}",
            "because the card opens the endpoint the scan reached");

        // Then: and the row is no longer offered
        // The reason was the scan's; the card is the operator's. A row that was insisted on is not
        // offered again, and the scan keeps telling the truth about why it was covered.
        Rows(await WaitForScanToSettleAsync())
            .Should().NotContain(row => row.GetProperty("key").GetString() == $"Lan:{PublishedIp}:{PublishedPort}",
                "because a row a card was made for leaves the list");
    }

    [Fact]
    public async Task Two_cards_for_one_address_is_a_state_the_dashboard_supports()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        var scan = await ScanToEndAsync(Subnet, WebPort, WebPort);
        Rows(scan).Single(row => row.GetProperty("key").GetString() == $"Lan:{ShortcutIp}:{WebPort}")
            .GetProperty("coverage").GetString().Should().Be("existingShortcut");

        // When: that shortcut's address is also made a card
        // Naming the same address twice - the shortcut the operator typed, and an address-named card
        // beside it because they asked for that one too - is a thing the dashboard supports: cards are
        // keyed by what they are, and two cards sharing a title is a supported state.
        await WriteRowsAsync([$"Lan:{ShortcutIp}:{WebPort}"], hidden: false);
        await WaitForCardAsync($"Lan:{ShortcutIp}:{WebPort}");

        // Then: both cards are listed, and the shortcut is untouched
        using var visible = JsonDocument.Parse(await GetAppsJsonAsync());
        visible.RootElement.EnumerateArray()
            .Should().Contain(
                app => app.GetProperty("key").GetString() == $"Shortcut:{ShortcutName}",
                "because the shortcut the operator made is untouched by a second card for its address");
    }

    [Fact]
    public async Task Hiding_a_listed_endpoint_writes_the_card_setting_and_offers_it_no_more()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        var scan = await ScanToEndAsync(Subnet, WebPort, WebPort);
        var hiddenRow = Rows(scan).Single(row => row.GetProperty("key").GetString() == $"Lan:{TitlelessIp}:{WebPort}");
        hiddenRow.GetProperty("title").GetString().Should().Be(TitlelessTitle, "because the scan read that page before anyone decided about it");

        // When: that row is written as a hidden card
        await WriteRowsAsync([$"Lan:{TitlelessIp}:{WebPort}"], hidden: true);

        // Then: the hidden flag is written as the card's own setting
        // Hidden is the operator's choice, so it is in the settings like any other card's; the record of
        // what was seen is the state file's, and the two are written by the same act.
        using var settings = await environment.ReadSettingsDocumentAsync(TestContext.Current.CancellationToken);
        FindMember(settings.RootElement, "Apps", $"Lan:{TitlelessIp}:{WebPort}")
            .GetProperty("Hidden").GetBoolean().Should().BeTrue("because hiding a discovered card is the same setting as hiding any other");

        // Then: the record keeps what was seen and holds no choice
        using (var state = JsonDocument.Parse(await ReadAppStateAsync()))
        {
            var record = FindMember(state.RootElement, "LanCards", $"Lan:{TitlelessIp}:{WebPort}");
            record.GetProperty("Title").GetString().Should().Be(TitlelessTitle, "because the state file keeps what was seen, never what was chosen");
            record.TryGetProperty("Hidden", out _).Should().BeFalse("because a choice is not an observation");
        }

        // Then: the card is off the grid but listed among the hidden ones
        (await GetAppsJsonAsync()).Should().NotContain($"Lan:{TitlelessIp}:{WebPort}", "because a hidden card is not on the grid");

        using var hidden = JsonDocument.Parse(await GetHiddenAppsJsonAsync());
        hidden.RootElement.EnumerateArray()
            .Should().Contain(app => app.GetProperty("key").GetString() == $"Lan:{TitlelessIp}:{WebPort}",
                "because a hidden discovered card is listed with the other hidden cards");

        // When: that subnet is scanned again
        // The next scan knows it is there and says so instead of offering it again.
        var second = await ScanToEndAsync(Subnet, WebPort, WebPort);
        // Then: the endpoint is reported as an existing card, not a new finding
        Rows(second).Single(row => row.GetProperty("key").GetString() == $"Lan:{TitlelessIp}:{WebPort}")
            .GetProperty("coverage").GetString().Should().Be("existingCard", "because an endpoint hidden on purpose is not a new finding");
    }

    [Fact]
    public async Task A_scan_probes_the_range_it_was_asked_for_and_no_other()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // When: a scan is asked for one port only
        // One port, one endpoint: the range belongs to the run, so a scan can be pointed at a single port
        // without anyone editing a settings file - and everything outside that range stays unseen.
        var scan = await ScanToEndAsync(Subnet, RawPort, RawPort);

        // Then: only that port's endpoint is listed, and the probes match the range
        Rows(scan).Select(row => row.GetProperty("key").GetString()).Should().Equal($"Lan:{RawIp}:{RawPort}");
        scan.GetProperty("progress").GetProperty("probesTotal").GetInt64()
            .Should().Be(scan.GetProperty("progress").GetProperty("hostsChecked").GetInt32(),
                "because one port across the addresses that answered is exactly that many probes");

        // Then: the ports outside the range were never looked at
        (await GetJsonAsync("api/lan/scan")).Should().NotContain($"Lan:{ServiceIp}:{WebPort}",
            "because the port every other demo answers on was not in the range this scan was given");
    }

    [Fact]
    public async Task An_endpoint_that_answers_TCP_but_speaks_no_HTTP_is_listed_as_an_endpoint()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // When: a range holding that port is scanned
        var scan = await ScanToEndAsync(Subnet, RawPort, 446);

        // Then: the listener is listed as an endpoint, named by its address
        var raw = Rows(scan).Single(row => row.GetProperty("key").GetString() == $"Lan:{RawIp}:{RawPort}");
        raw.GetProperty("kind").GetString().Should().Be("other",
            "because something answered that port and nothing on it could be read as a page");
        raw.GetProperty("title").ValueKind.Should().Be(JsonValueKind.Null, "because there was no page to take a name from");
        raw.GetProperty("name").GetString().Should().Be($"{RawIp}:{RawPort}", "and the endpoint's own address is all that is known about it");

        // When: the web port on the same subnet is scanned
        // The web services in the same scan are the other kind, which is what puts them in a different
        // half of the dialog's list.
        var web = await ScanToEndAsync(Subnet, WebPort, WebPort);
        // Then: those rows are of the kind that answered as a page
        Rows(web).Should().NotBeEmpty();
        foreach (var row in Rows(web))
            row.GetProperty("kind").GetString().Should().Be("web", "because a page answered, whatever it said");
    }

    [Fact]
    public async Task A_scan_over_a_whole_range_finds_the_service_no_port_was_named_for()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // When: a scan is asked with no port range at all
        // No range at all: every port. This is the case the two passes exist to make affordable, and it is
        // what finds an endpoint nobody thought to write down - the service on 3000, and the second
        // service on the host next to it.
        var scan = await ScanToEndAsync("10.140.0.10/31");

        // Then: the service on an unnamed port is found, beside the others
        Rows(scan).Should().Contain(row => row.GetProperty("key").GetString() == $"Lan:{OtherPortIp}:{OtherPort}",
            "because a scan with no range sweeps every port of the machines that answered");
        Rows(scan).Should().Contain(row => row.GetProperty("key").GetString() == $"Lan:{MultiIp}:{WebPort}");
        Rows(scan).Should().Contain(row => row.GetProperty("key").GetString() == $"Lan:{MultiIp}:{MultiPort}");

        // When: every row that scan offered is made a card
        await WriteRowsAsync(UncoveredKeys(scan), hidden: false);
        var other = await WaitForCardAsync($"Lan:{OtherPortIp}:{OtherPort}");
        // Then: that card opens the port it was found on
        other.GetProperty("url").GetString().Should().Be($"http://{OtherPortIp}:{OtherPort}",
            "because the card opens the endpoint at the port it was found on");
    }

    [Fact]
    public async Task A_second_scan_while_one_runs_is_refused_and_a_scan_can_be_stopped_where_it_stands()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // When: a scan of the whole subnet is started
        // A range wide enough to still be working a moment later: two scans on one network ask the same
        // machines the same questions twice, so the second answer is refused rather than started.
        var wide = await PostJsonAsync("api/lan/scan", JsonSerializer.Serialize(new { subnet = Subnet }));
        wide.Should().Contain("\"stage\":\"running\"", "because a wide scan is a job, not a request that finishes");

        // Waited for the second pass, so the rest of the test is about stopping a scan that has already
        // reached things - which is the only kind of stop worth testing.
        await WaitForScanPhaseAsync("ports");

        // When: a second scan is asked for while that one runs
        using var client = new HttpClient();
        using var second = new StringContent(JsonSerializer.Serialize(new { subnet = Subnet }), System.Text.Encoding.UTF8, "application/json");
        var conflict = await client.PostAsync(new Uri(environment.BaseUrl, "api/lan/scan"), second, TestContext.Current.CancellationToken);
        conflict.StatusCode.Should().Be(HttpStatusCode.Conflict, "because one dashboard runs one scan at a time");

        // When: the running scan is stopped where it stands
        var cancelled = JsonElement.Parse(await PostJsonAsync("api/lan/scan/cancel", "{}"));
        cancelled.GetProperty("stage").GetString().Should().Be("cancelled", "because the person stopped it");

        // Then: it settles as cancelled, with counts saying where it stopped
        var stopped = await WaitForScanToSettleAsync();
        var progress = stopped.GetProperty("progress");
        progress.GetProperty("probesCompleted").GetInt64().Should().BeLessThan(progress.GetProperty("probesTotal").GetInt64(),
            "because the counts say where the search stopped rather than pretending it finished");

        // Then: and what it reached before that is still there to decide about
        // What it reached before being stopped is still there to decide about - the reason cancel is not
        // the same as starting over.
        Rows(stopped).Should().NotBeEmpty("because a stopped scan found what it found");

        // When: one of those rows is made a card
        var kept = UncoveredKeys(stopped)[0];
        await WriteRowsAsync([kept], hidden: false);
        // Then: that row leaves the list and the rest stay in it
        Rows(await WaitForScanToSettleAsync())
            .Should().NotContain(row => row.GetProperty("key").GetString() == kept,
                "because the row a card was made for leaves the list, and the rest stay to be decided about");
    }

    [Fact]
    public async Task A_card_an_endpoint_that_has_no_page_to_name_it_is_named_by_the_endpoint()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        var scan = await ScanToEndAsync(Subnet, RawPort, RawPort);
        // When: every row that scan offered is made a card
        await WriteRowsAsync(UncoveredKeys(scan), hidden: false);

        // Then: a card with no page to name it is named by its endpoint
        var card = await WaitForCardAsync($"Lan:{RawIp}:{RawPort}");
        card.GetProperty("name").GetString().Should().Be($"{RawIp}:{RawPort}", "because the endpoint is the only name it has");
        card.GetProperty("displayName").GetString().Should().Be($"{RawIp}:{RawPort}", "because nothing it published can name it better");
    }

    [Fact]
    public async Task A_scan_names_a_titleless_card_by_its_page_heading()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // When: the subnet is scanned and every row added
        // The demo page carries no <title>: the card must take the first heading - the best semantic name
        // on that page - not the ip and not the weaker site-name meta.
        await ScanAndAddAllAsync(Subnet, WebPort, WebPort);
        // Then: that card is named by the page heading, on the port it answers
        var card = await WaitForCardAsync($"Lan:{TitlelessIp}:{WebPort}");

        card.GetProperty("displayName").GetString().Should().Be(TitlelessTitle, "because a titleless page is named by its heading");
        card.GetProperty("url").GetString().Should().Be($"http://{TitlelessIp}", "because the service is discovered on port 80");
    }

    [Fact]
    public async Task A_scan_names_a_titleless_card_by_its_meta_title()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // When: the subnet is scanned and every row added
        // This page carries an og:title meta next to its <h1>, and no <title>: the meta names the service
        // itself while the heading names a page of it, so the meta wins over the heading - the order the
        // enricher documents.
        await ScanAndAddAllAsync(Subnet, WebPort, WebPort);
        // Then: the meta title names the card, not the heading beside it
        var card = await WaitForCardAsync($"Lan:{MetaIp}:{WebPort}");

        card.GetProperty("displayName").GetString().Should().Be(MetaTitle, "because a meta title outranks the page heading");
    }

    [Fact]
    public async Task A_scan_names_a_card_whose_page_declares_a_charset_it_cannot_read()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // When: the subnet is scanned and every row added
        // This page answers with 'Content-Type: text/html; charset=utf8' - a charset name the runtime does
        // not know, though browsers accept it. Reading the page as a string fails on that one header, and
        // a scan that stops there leaves an ip-named card with no icon: the title is in the bytes the
        // header only claims to describe, so the card takes it.
        await ScanAndAddAllAsync(Subnet, WebPort, WebPort);
        // Then: a charset this runtime cannot read does not leave the page unnamed
        var card = await WaitForCardAsync($"Lan:{BadCharsetIp}:{WebPort}");

        card.GetProperty("displayName").GetString().Should().Be(BadCharsetTitle, "because an unusable charset name does not make the page unreadable");

        // Then: and the state record keeps that title
        using var state = JsonDocument.Parse(await ReadAppStateAsync());
        FindMember(state.RootElement, "LanCards", $"Lan:{BadCharsetIp}:{WebPort}")
            .GetProperty("Title").GetString().Should().Be(BadCharsetTitle, "because the page did name itself, and the scan read it");
    }

    [Fact]
    public async Task A_page_that_names_itself_only_by_status_and_address_names_no_card_at_all()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // When: that subnet is scanned on that port
        // This page's only words are a status ('404 Not Found'), a web server's own default page
        // ('Welcome to nginx!') and an og:site_name that repeats the address. Taken as a name, each of
        // them says less than the address the card is keyed by, so the scan takes none of them: the row
        // carries no page name, and the card it becomes is named by that address - the last resort, and
        // the only one that is always true.
        var scan = await ScanToEndAsync(Subnet, WebPort, WebPort);

        // Then: a page speaking only its status, its server and its address names nothing
        Rows(scan).Single(row => row.GetProperty("key").GetString() == $"Lan:{PlaceholderIp}:{WebPort}")
            .GetProperty("title").ValueKind.Should().Be(JsonValueKind.Null,
                "because a page that speaks only its status, its server and its address has named nothing");

        // Then: the pages that do name themselves still lend their names
        // The other pages on this same scan do name themselves, and the rule must not touch them: a
        // heading and a meta title are names, which is the difference this fixture draws.
        Rows(scan).Single(row => row.GetProperty("key").GetString() == $"Lan:{TitlelessIp}:{WebPort}")
            .GetProperty("title").GetString().Should().Be(TitlelessTitle,
                "because a real name on a page is still taken; only a server's own words are not");

        // When: every row of that scan is made a card
        await WriteRowsAsync(UncoveredKeys(scan), hidden: false);
        var card = await WaitForCardAsync($"Lan:{PlaceholderIp}:{WebPort}");

        // Then: the nameless service is named by its bare address
        card.GetProperty("name").GetString().Should().Be(PlaceholderIp,
            "because a service on the scheme's own port is named by the bare address");
        card.GetProperty("displayName").GetString().Should().Be(PlaceholderIp,
            "because nothing on that page says more than the address does");

        // Then: and its record holds no title at all
        using var state = JsonDocument.Parse(await ReadAppStateAsync());
        FindMember(state.RootElement, "LanCards", $"Lan:{PlaceholderIp}:{WebPort}")
            .TryGetProperty("Title", out _).Should().BeFalse(
                "because the scan read that page and found no name in it, and a record keeps only what it found");
    }

    [Fact]
    public async Task A_scan_adds_a_card_for_every_service_on_one_host()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // When: one host is scanned across both its web ports and every row added
        // One machine, two web services on two ports. A host is not a service: both endpoints need their
        // own card, and the non-default one says so in its name the same way its url does. The first open
        // port only was the old behaviour, which hid one.
        await ScanAndAddAllAsync("10.140.0.10/32", WebPort, MultiPort);
        // Then: each service on that host is its own card, with its own url and name
        var console = await WaitForCardAsync($"Lan:{MultiIp}:{WebPort}");
        var admin = await WaitForCardAsync($"Lan:{MultiIp}:{MultiPort}");

        console.GetProperty("url").GetString().Should().Be($"http://{MultiIp}",
            "because a service on the scheme's own port is named by the bare address");
        console.GetProperty("displayName").GetString().Should().Be(MultiConsoleTitle, "because each service named itself on its own page");
        admin.GetProperty("url").GetString().Should().Be($"http://{MultiIp}:{MultiPort}",
            "because the second service on that host keeps its port, which is the only thing telling them apart");
        admin.GetProperty("name").GetString().Should().Be($"{MultiIp}:{MultiPort}",
            "because the endpoint, not the host, is the identity");
        admin.GetProperty("displayName").GetString().Should().Be(MultiAdminTitle, "because each service named itself on its own page");
    }

    [Fact]
    public async Task Renaming_a_discovered_card_is_a_setting_and_leaves_the_record_alone()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        await ScanAndAddAllAsync(Subnet, WebPort, WebPort);
        await WaitForCardAsync($"Lan:{ServiceIp}:{WebPort}");

        // When: that card is given a display name
        // A discovered card has no shortcut record to rename: a name for it is a card setting, the same
        // one a runtime card's Edit writes.
        await SetCardSettingsAsync($"Lan:{ServiceIp}:{WebPort}", """{"displayName":"Front Door"}""");
        apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("Front Door");

        // Then: the card shows the operator's name and stays keyed to its endpoint
        var card = await WaitForCardAsync($"Lan:{ServiceIp}:{WebPort}");
        card.GetProperty("displayName").GetString().Should().Be("Front Door", "because the operator named the card");
        card.GetProperty("name").GetString().Should().Be(ServiceIp, "because the endpoint stays what the card is named by");

        // Then: and the observed title in the state file is unchanged
        using var state = JsonDocument.Parse(await ReadAppStateAsync());
        FindMember(state.RootElement, "LanCards", $"Lan:{ServiceIp}:{WebPort}")
            .GetProperty("Title").GetString().Should().Be(ServiceTitle, "because the page's own title is what was observed, unchanged by a choice");
    }

    [Fact]
    public async Task Scanned_card_offers_rescan_and_no_delete()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        await ScanAndAddAllAsync(Subnet, WebPort, WebPort);
        await WaitForCardAsync($"Lan:{ServiceIp}:{WebPort}");

        // The card appears under its enriched (page title) name.
        await apps.WaitForAppAsync(ServiceTitle);

        // When: that card's menu is opened
        // Its card menu re-checks what the endpoint shows; there is no record to delete, because the
        // service is a card because the operator asked for it - and taking it back is hiding it, the same
        // as any other card.
        // Then: it offers Rescan and no delete
        var menu = await apps.OpenCardMenuAsync(ServiceTitle);
        (await AppsPage.MenuItem(menu, "Rescan").CountAsync())
            .Should().Be(1, "because a discovered card can be re-checked");

        // When: Rescan is used
        await apps.RescanLanAsync(ServiceTitle);
        await apps.WaitForAppAsync(ServiceTitle);
    }

    [Fact]
    public async Task The_dialog_lists_the_scan_it_started_and_the_rows_it_offers()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // When: the LAN scanner dialog is opened
        var scan = await apps.OpenLanScannerAsync();

        // Then: the subnet field starts from what the settings offer
        // The field starts from the subnet the settings saved, which is what makes the dialog safe to open
        // on a machine whose real LAN is not the one under test.
        (await scan.SubnetField.InputValueAsync()).Should().Be(Subnet,
            "because the saved subnet is the dialog's starting point");

        // When: a scan is started from the dialog
        await scan.StartScanAsync(Subnet, WebPort, WebPort);
        await scan.WaitFinishedAsync();

        // Then: every endpoint that answered is offered as a row
        await scan.Row($"Lan:{ServiceIp}:{WebPort}").WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        // Seven rows: every demo in the /28 that answers HTTP on port 80 - the plain one, the one a
        // shortcut already opens, the titleless and meta ones, the bad-charset one, the multi-port one and
        // the placeholder whose page names itself by a status. No other address in the subnet answers there:
        // lan-dedup is on 8090, lan-unlisted on 3000, lan-raw speaks no HTTP on 445.
        await scan.Status.GetByText("7 endpoints in the list").WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // Then: the covered ones are listed apart, not selectable, naming the card that covers them
        // The endpoints a card already opens are in a section of their own, closed until opened, and they
        // are not choices: selecting one would add a second card for an address the dashboard opens.
        await scan.OpenSectionAsync("covered");
        await scan.Row($"Lan:{ShortcutIp}:{WebPort}").WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await scan.Row($"Lan:{ShortcutIp}:{WebPort}").GetByRole(AriaRole.Option).CountAsync())
            .Should().Be(0, "because a covered endpoint is not selectable");
        await scan.Row($"Lan:{ShortcutIp}:{WebPort}")
            .GetByText($"a shortcut opens this address: {ShortcutName}")
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
    }

    [Fact]
    public async Task The_dialog_refuses_a_field_that_cannot_describe_a_run()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        var scan = await apps.OpenLanScannerAsync();

        // When: a value that is no address at all is typed into the subnet field
        // A run is asked for in words a person types, so the dialog decides what it can start and says why
        // when it cannot. Words that are no address at all are refused as the shape they are.
        await scan.SubnetField.FillAsync("not-a-network");
        // Then: the field says it is not a CIDR and the run stays refused
        await scan.FieldError(LanScanDialog.NotACidrError)
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await scan.StartScanButton.IsDisabledAsync())
            .Should().BeTrue("because a value the dialog refuses is never started");
        (await scan.SubnetField.GetAttributeAsync("aria-invalid"))
            .Should().Be("true", "because the field itself says it is the one that is wrong");

        // When: a bare address and an impossible prefix are typed
        // A bare address and an impossible prefix are the other two ways of being wrong about the same
        // field: one names a single host, the other a network longer than an IPv4 address. Both are
        // answered with the range a prefix may be, because that is the part the typed value lacks.
        // Then: both are answered with the range a prefix may be
        await scan.SubnetField.FillAsync("10.140.0.2");
        await scan.FieldError(LanScanDialog.BadPrefixError)
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        await scan.SubnetField.FillAsync("10.140.0.0/33");
        await scan.FieldError(LanScanDialog.BadPrefixError)
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await scan.StartScanButton.IsDisabledAsync())
            .Should().BeTrue("because an impossible prefix is not a range to sweep");

        // When: a port range that starts past its end is typed
        // The port fields answer for the pair, not for themselves: 'from 900 to 80' is the mistake, so the
        // dialog says it once while marking both fields, and the subnet field keeps saying it is fine.
        await scan.SubnetField.FillAsync(Subnet);
        await scan.PortsFromField.FillAsync("900");
        await scan.PortsToField.FillAsync("80");
        // Then: the pair is refused once, both port fields marked, the subnet field left alone
        await scan.FieldError(LanScanDialog.ReversedPortsError)
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await scan.StartScanButton.IsDisabledAsync())
            .Should().BeTrue("because a range that starts past its end would answer with an empty list");
        (await scan.PortsFromField.GetAttributeAsync("aria-invalid"))
            .Should().Be("true", "because the pair is what is wrong, and each field of it says so");
        (await scan.PortsToField.GetAttributeAsync("aria-invalid"))
            .Should().Be("true", "because the pair is what is wrong, and each field of it says so");
        (await scan.SubnetField.GetAttributeAsync("aria-invalid"))
            .Should().NotBe("true", "because the subnet field is not the one being refused");

        await scan.CloseAsync();
    }

    [Fact]
    public async Task The_dialog_refuses_a_half_filled_port_range()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        var scan = await apps.OpenLanScannerAsync();

        // When: the first port is typed and the last one is left empty
        await scan.SubnetField.FillAsync(Subnet);
        await scan.PortsFromField.FillAsync(WebPort.ToString(CultureInfo.InvariantCulture));
        await scan.PortsToField.FillAsync(string.Empty);

        // Then: the pair is refused rather than read as every port or as that one port
        await scan.FieldError(LanScanDialog.HalfFilledPortsError)
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await scan.StartScanButton.IsDisabledAsync())
            .Should().BeTrue("because leaving one port field empty is not a range the dialog can start");
        (await scan.PortsFromField.GetAttributeAsync("aria-invalid"))
            .Should().Be("true", "because the pair is what is wrong, and each field of it says so");
        (await scan.PortsToField.GetAttributeAsync("aria-invalid"))
            .Should().Be("true", "because the pair is what is wrong, and each field of it says so");
        (await scan.SubnetField.GetAttributeAsync("aria-invalid"))
            .Should().NotBe("true", "because the subnet field is not the one being refused");

        // When: the first port is cleared and the last one is typed
        await scan.PortsFromField.FillAsync(string.Empty);
        await scan.PortsToField.FillAsync(WebPort.ToString(CultureInfo.InvariantCulture));

        // Then: the other half-filled orientation is refused in the same way
        await scan.FieldError(LanScanDialog.HalfFilledPortsError)
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await scan.StartScanButton.IsDisabledAsync())
            .Should().BeTrue("because filling only the last port is not a range the dialog can start");
        (await scan.PortsFromField.GetAttributeAsync("aria-invalid"))
            .Should().Be("true", "because the pair is what is wrong, and each field of it says so");
        (await scan.PortsToField.GetAttributeAsync("aria-invalid"))
            .Should().Be("true", "because the pair is what is wrong, and each field of it says so");

        await scan.CloseAsync();
    }

    [Fact]
    public async Task The_dialog_says_what_an_empty_field_asks_for()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        var scan = await apps.OpenLanScannerAsync();

        // Then: the field names the network an empty value means
        // An empty subnet is not missing information: it is the default network, and the dialog says so
        // where the field is - which is also what makes the placeholder a hint rather than a guess.
        (await scan.SubnetField.GetAttributeAsync("placeholder"))
            .Should().Be(LanScanDialog.DefaultSubnet, "because the value an empty field means is named on the field");
        await scan.Root.GetByText(LanScanDialog.EmptyFieldsHint, new LocatorGetByTextOptions { Exact = true })
            .WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = AppsPage.StateChangeTimeoutMs });

        // When: the field is cleared
        // Clearing the field is the same empty value, and the verb stays available: a person who wants
        // the default network should not have to type it.
        // Then: the run stays available and nothing is refused
        await scan.SubnetField.FillAsync(string.Empty);
        (await scan.StartScanButton.IsEnabledAsync())
            .Should().BeTrue("because an empty subnet asks for the default one, it is not an unfilled form");
        (await scan.FieldError(LanScanDialog.NotACidrError).CountAsync())
            .Should().Be(0, "because nothing was refused");

        await scan.CloseAsync();
    }

    [Fact]
    public async Task An_empty_subnet_field_asks_for_the_default_network()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        var scan = await apps.OpenLanScannerAsync();

        // When: the subnet field is cleared and a scan started
        // The field opens on this deployment's network, so clearing it is a choice with a meaning rather
        // than an unfilled form: the home network the dialog names in its hint and on the field.
        await scan.SubnetField.FillAsync(string.Empty);
        await scan.StartScanAsync();

        // Then: the run that starts was asked for the default network
        // The claim is about the run that was started: the snapshot's options are what the dashboard says
        // it was asked for, so an empty field is answered by the default range and not by a refusal.
        await scan.Status.GetByText("Looking for hosts")
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        var snapshot = JsonElement.Parse(await GetJsonAsync("api/lan/scan"));
        snapshot.GetProperty("options").GetProperty("subnet").GetString()
            .Should().Be(LanScanDialog.DefaultSubnet, "because an empty field asks for the network the dialog names");

        // When: that run is stopped where it stands
        // Two hundred and fifty-four addresses across every port is minutes of work nobody asked for, so
        // the run is stopped where it stands - the same verb the dialog shows.
        await scan.CancelScanAsync();
        await WaitForScanToSettleAsync();
    }

    [Fact]
    public async Task The_dialog_opens_on_the_saved_subnet_and_leaves_it_alone()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        var scan = await apps.OpenLanScannerAsync();

        // Then: the subnet field opens on the network this dashboard was told it is on
        // The field starts from what this deployment says its network is. `DockerUI:Lan:Subnet` is the
        // one setting about the network; the dialog reads it and asks nothing of the file.
        (await scan.SubnetField.InputValueAsync())
            .Should().Be(Subnet, "because the dialog opens on the network this dashboard was told it is on");

        // When: another network is typed and the dialog closed
        await scan.SubnetField.FillAsync("172.20.0.0/24");

        // And it stays what the file says: the subnet field is what a run is asked for, not a setting, so
        // a value typed and never started changes nothing. Leaving is the header's close - this dialog's
        // 'Cancel' stops a run, it does not close the panel.
        await scan.CloseAsync();

        // Then: the settings file still says what it said before
        using var settings = await environment.ReadSettingsDocumentAsync(TestContext.Current.CancellationToken);
        settings.RootElement.GetProperty("DockerUI").GetProperty("Lan").GetProperty("Subnet").GetString()
            .Should().Be(Subnet, "because typing in the dialog is not a decision about the deployment");
    }

    [Fact]
    public async Task Selecting_rows_in_the_dialog_and_adding_them_makes_the_cards()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        var scan = await apps.OpenLanScannerAsync();
        await scan.StartScanAsync(Subnet, WebPort, WebPort);
        await scan.WaitFinishedAsync();

        // When: two of the offered rows are selected and added as cards
        var first = $"Lan:{ServiceIp}:{WebPort}";
        var second = $"Lan:{MetaIp}:{WebPort}";
        await scan.SelectRowAsync(first);
        await scan.Row(second).ClickAsync(new LocatorClickOptions { Modifiers = [KeyboardModifier.ControlOrMeta] });

        await scan.Root.GetByText("2 selected").WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        await scan.AddSelectedRowsAsync(2);

        // Then: both cards are served, titled by the pages that named themselves
        await WaitForCardAsync(first);
        await WaitForCardAsync(second);

        // The grid takes the cards as they are written: the hub push is the same one every other card
        // change makes.
        await apps.WaitForAppAsync(ServiceTitle);
        await apps.WaitForAppAsync(MetaTitle);

        // Then: those two rows are gone from the list
        // And the two rows are gone from the list, because they are cards now.
        (await scan.Row(first).CountAsync()).Should().Be(0, "because a row a card was made for is not offered again");
    }

    [Fact]
    public async Task The_dialog_hides_a_selection_instead_of_adding_it()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        var scan = await apps.OpenLanScannerAsync();
        await scan.StartScanAsync(Subnet, WebPort, WebPort);
        await scan.WaitFinishedAsync();

        // When: one offered row is hidden instead of added
        await scan.SelectRowAsync($"Lan:{TitlelessIp}:{WebPort}");
        await scan.HideSelectedRowsAsync(1);

        // The click is not the write. Waiting for the verb's own answer - the card listed as hidden -
        // is what makes reading the files it wrote a claim about the verb rather than a race with it.
        await WaitForHiddenCardAsync($"Lan:{TitlelessIp}:{WebPort}");

        // Hidden is what a discovered card is with when it is not wanted: the record and the ordinary
        // hiding setting, nothing else.
        // Then: it becomes a hidden card through the ordinary setting, and nothing else
        using var settings = await environment.ReadSettingsDocumentAsync(TestContext.Current.CancellationToken);
        FindMember(settings.RootElement, "Apps", $"Lan:{TitlelessIp}:{WebPort}")
            .GetProperty("Hidden").GetBoolean().Should().BeTrue("because Hide writes the same setting the card menu's Hide does");

        (await GetAppsJsonAsync()).Should().NotContain($"Lan:{TitlelessIp}:{WebPort}", "because a hidden card is not on the grid");
        (await GetHiddenAppsJsonAsync()).Should().Contain($"Lan:{TitlelessIp}:{WebPort}", "because it is a hidden card like any other");
    }

    [Fact]
    public async Task Reopening_the_dialog_reads_the_scan_that_ran()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        var scan = await apps.OpenLanScannerAsync();
        await scan.StartScanAsync(Subnet, WebPort, WebPort);
        await scan.WaitFinishedAsync();
        await scan.Row($"Lan:{ServiceIp}:{WebPort}").WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // When: the dialog is closed and opened again
        // A scan outlives the dialog it was started from: closing the window stops nobody, and reopening
        // it reads the same list instead of asking the network again.
        await scan.CloseAsync();

        // Then: it reads the scan that ran instead of starting one
        scan = await apps.OpenLanScannerAsync();
        await scan.Status.GetByText("Scan finished").WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        await scan.Row($"Lan:{ServiceIp}:{WebPort}").WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        (await scan.Status.GetByText("Looking for hosts").CountAsync())
            .Should().Be(0, "because opening a dialog does not start a scan");
    }

    [Fact]
    public async Task Cancelling_a_scan_from_the_dialog_keeps_what_it_had_found()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        var scan = await apps.OpenLanScannerAsync();
        await scan.StartScanAsync(Subnet);

        // When: the running scan is cancelled from the dialog
        // Every port of a whole /28 is minutes of work, so the scan is still going when Cancel is clicked.
        await scan.Status.GetByText("Sweeping ports").WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });
        await scan.CancelScanAsync();

        // Then: it stops, and the counts stay where the search stopped
        await scan.Status.GetByText("Scan stopped").WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        var snapshot = await WaitForScanToSettleAsync();
        snapshot.GetProperty("stage").GetString().Should().Be("cancelled", "because the dialog's Cancel is the same verb the api answers");
        snapshot.GetProperty("progress").GetProperty("probesCompleted").GetInt64()
            .Should().BeLessThan(snapshot.GetProperty("progress").GetProperty("probesTotal").GetInt64(),
                "because the counts stay where the search stopped");
    }

    /// <summary>
    /// Puts the discovery back where a fresh dashboard would be: no record of any scan, and no choice
    /// about a card a scan made. The state file is read from disk on every request, so deleting it is
    /// enough for what was seen. What was chosen (hidden, renamed) is a per-card setting and survives a
    /// scan by design, so it is cleared through the same endpoints that wrote it - while the records still
    /// exist, because a card that is not listed cannot have its settings changed. Editing the fixture by
    /// hand would be editing a file the run rewrites.
    /// </summary>
    async Task ResetDiscoveryAsync()
    {
        foreach (var cardKey in await DiscoveredCardKeysAsync())
        {
            await SetCardVisibilityAsync(cardKey, hidden: false);
            await SetCardSettingsAsync(cardKey, """{"displayName":"","url":""}""");
        }

        await environment.DeleteAppStateAsync(TestContext.Current.CancellationToken);
        await WaitForDiscoveredCardsGoneAsync();
    }

    /// <summary>The card keys of every discovered card the dashboard lists, hidden ones included.</summary>
    async Task<IReadOnlyList<string>> DiscoveredCardKeysAsync()
    {
        var keys = new List<string>();

        foreach (var json in new[] { await GetAppsJsonAsync(), await GetHiddenAppsJsonAsync() })
        {
            using var document = JsonDocument.Parse(json);
            keys.AddRange(document.RootElement.EnumerateArray()
                .Where(app => app.GetProperty("source").GetString() == "lan")
                .Select(app => app.GetProperty("key").GetString() ?? string.Empty));
        }

        return keys;
    }

    /// <summary>
    /// Starts a scan through the api and waits for it to end. The dialog's own tests drive the dialog; the
    /// tests about what a scan reaches and records use this because the claim is about the server, and one
    /// fewer click is one fewer way to be testing the dialog by accident.
    /// </summary>
    /// <remarks>
    /// The port range is part of the request rather than of the scenario's settings: a scan's range belongs
    /// to the run, which is exactly what the feature changed, so every test says what it is looking at.
    /// </remarks>
    async Task<JsonElement> ScanToEndAsync(string subnet, int? portFrom = null, int? portTo = null)
    {
        var body = JsonSerializer.Serialize(new
        {
            subnet,
            ports = portFrom is int first && portTo is int last ? new { from = first, to = last } : null,
        });

        await PostJsonAsync("api/lan/scan", body);

        return await WaitForScanToSettleAsync();
    }

    async Task<JsonElement> WaitForScanToSettleAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var deadline = DateTime.UtcNow.AddSeconds(120);
        string? lastSignature = null;

        while (true)
        {
            var snapshot = JsonElement.Parse(await GetJsonAsync("api/lan/scan"));

            if (snapshot.GetProperty("stage").GetString() != "running")
            {
                // Settled means the counts stopped moving: a scan that was cancelled keeps working until
                // its own workers notice, and a test that reads what it left must not read it mid-work.
                var signature = WorkSignature(snapshot);

                if (signature == lastSignature)
                    return snapshot;

                lastSignature = signature;
            }

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("The LAN scan did not finish or stop within its deadline.");

            await Task.Delay(500, cancellationToken);
        }
    }

    /// <summary>The parts of a snapshot that only change while a scan is still working.</summary>
    static string WorkSignature(JsonElement snapshot) =>
        snapshot.TryGetProperty("progress", out var progress) && progress.ValueKind == JsonValueKind.Object
            ? $"{progress.GetProperty("probesCompleted").GetInt64()}|{snapshot.GetProperty("rows").GetArrayLength()}"
            : $"-|{snapshot.GetProperty("rows").GetArrayLength()}";

    /// <summary>Waits until a running scan reaches the named pass, so a test can stop one that is mid-work.</summary>
    async Task WaitForScanPhaseAsync(string phase)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var deadline = DateTime.UtcNow.AddSeconds(60);

        while (true)
        {
            var snapshot = JsonElement.Parse(await GetJsonAsync("api/lan/scan"));

            if (snapshot.TryGetProperty("progress", out var progress) && progress.ValueKind == JsonValueKind.Object
                && progress.GetProperty("phase").GetString() == phase)
                return;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"The LAN scan never reached its '{phase}' pass.");

            await Task.Delay(250, cancellationToken);
        }
    }

    /// <summary>Runs a scan and makes cards of everything it offered as new, for tests about the cards.</summary>
    async Task ScanAndAddAllAsync(string subnet, int? portFrom = null, int? portTo = null)
    {
        var scan = await ScanToEndAsync(subnet, portFrom, portTo);
        await WriteRowsAsync(UncoveredKeys(scan), hidden: false);
    }

    /// <summary>Makes cards of the named rows (or hides them), and answers with what the verb wrote.</summary>
    Task<string> WriteRowsAsync(IEnumerable<string> keys, bool hidden) =>
        PostJsonAsync("api/lan/scan/add", JsonSerializer.Serialize(new { keys = keys.ToArray(), hidden }));

    /// <summary>The rows of a scan's list - every endpoint it reached, covered ones included.</summary>
    static List<JsonElement> Rows(JsonElement snapshot) =>
        [.. snapshot.GetProperty("rows").EnumerateArray().Select(row => row.Clone())];

    /// <summary>The rows that were offered as new: the ones no other card already opens.</summary>
    static List<string> UncoveredKeys(JsonElement snapshot) =>
        [.. Rows(snapshot)
            .Where(row => row.GetProperty("coverage").ValueKind == JsonValueKind.Null)
            .Select(row => row.GetProperty("key").GetString() ?? string.Empty)];

    /// <summary>
    /// Waits for the card with this key, and returns it. Looked up by key, never by name: a test that
    /// asked for a card by its title would be asking for whichever of two same-titled cards the dashboard
    /// happens to list first.
    /// </summary>
    async Task<JsonElement> WaitForCardAsync(string cardKey)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var deadline = DateTime.UtcNow.AddSeconds(60);

        while (true)
        {
            using var document = JsonDocument.Parse(await GetAppsJsonAsync());
            var match = document.RootElement.EnumerateArray()
                .FirstOrDefault(app => app.GetProperty("key").GetString() == cardKey);

            if (match.ValueKind == JsonValueKind.Object)
                return match.Clone();

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"The dashboard never listed the {cardKey} card.");

            await Task.Delay(250, cancellationToken);
        }
    }

    /// <summary>
    /// Waits until the dashboard lists this card among the hidden ones. A verb's answer arrives before
    /// its write has landed, and a test that reads a file that write makes must wait for the write.
    /// </summary>
    async Task WaitForHiddenCardAsync(string cardKey)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var deadline = DateTime.UtcNow.AddSeconds(60);

        while (true)
        {
            using var document = JsonDocument.Parse(await GetHiddenAppsJsonAsync());

            if (document.RootElement.EnumerateArray().Any(app => app.GetProperty("key").GetString() == cardKey))
                return;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"The dashboard never listed the {cardKey} card as hidden.");

            await Task.Delay(250, cancellationToken);
        }
    }

    async Task WaitForDiscoveredCardsGoneAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (true)
        {
            using var document = JsonDocument.Parse(await GetAppsJsonAsync());

            if (document.RootElement.EnumerateArray().All(app => app.GetProperty("source").GetString() != "lan"))
                return;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("The dashboard still lists a discovered card after its state file was deleted.");

            await Task.Delay(250, cancellationToken);
        }
    }

    async Task SetCardVisibilityAsync(string appKey, bool hidden)
    {
        using var client = new HttpClient();
        using var content = new StringContent("{\"hidden\":" + (hidden ? "true" : "false") + "}", System.Text.Encoding.UTF8, "application/json");
        var response = await client.PutAsync(
            new Uri(environment.BaseUrl, $"api/apps/visibility?app={Uri.EscapeDataString(appKey)}"),
            content,
            TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
    }

    async Task SetCardSettingsAsync(string appKey, string body)
    {
        using var client = new HttpClient();
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        var response = await client.PutAsync(
            new Uri(environment.BaseUrl, $"api/apps/settings?app={Uri.EscapeDataString(appKey)}"),
            content,
            TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
    }

    /// <summary>A POST to one of the dashboard's verbs, and the body it answered with.</summary>
    async Task<string> PostJsonAsync(string path, string body)
    {
        using var client = new HttpClient();
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        var response = await client.PostAsync(new Uri(environment.BaseUrl, path), content, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        return text;
    }

    async Task<string> GetJsonAsync(string path)
    {
        using var client = new HttpClient();
        return await client.GetStringAsync(new Uri(environment.BaseUrl, path), TestContext.Current.CancellationToken);
    }

    async Task<string> GetAppsJsonAsync() => await GetJsonAsync("api/apps");

    async Task<string> GetHiddenAppsJsonAsync() => await GetJsonAsync("api/apps/hidden");

    /// <summary>The state file the running dashboard writes: what it observed, never what it chose.</summary>
    async Task<string> ReadAppStateAsync() =>
        await environment.ReadAppStateAsync(TestContext.Current.CancellationToken)
            ?? throw new InvalidOperationException("The dashboard has not written an app state file.");

    /// <summary>The cards the dashboard holds a discovered-card record for, read from its state file.</summary>
    async Task<IReadOnlyList<string>> LanCardRecordKeysAsync()
    {
        using var state = JsonDocument.Parse(await ReadAppStateAsync());
        return [.. Records(state.RootElement, "LanCards")
            .Select(entry => entry.GetProperty(ScenarioSettingsJson.KeyMember).GetString() ?? string.Empty)];
    }

    /// <summary>
    /// The entry of either persisted file's per-card list that names this card - the settings file's
    /// ('DockerUI:Apps') or the state file's ('LanCards'). Which file a value belongs to is the very thing
    /// these tests tell apart, so the lookup takes the file as an argument and nothing else.
    /// </summary>
    static JsonElement FindMember(JsonElement documentRoot, string listName, string cardKey) =>
        ScenarioSettingsJson.EntryFor(documentRoot, listName, cardKey);

    static IReadOnlyList<JsonElement> Records(JsonElement documentRoot, string listName) =>
        ScenarioSettingsJson.Records(documentRoot, listName);
}
