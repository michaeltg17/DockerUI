using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using System.Net;
using System.Text.Json;
using Xunit;

namespace E2E.Tests.Lan;

/// <summary>
/// End-to-end tests for on-demand LAN discovery: the subnet scan finds the demo services,
/// records what each endpoint showed (its url, page title, favicon) in the dashboard's own state
/// file, and shows a card per open endpoint, named by that address and enriched with the page
/// name - the title, or for a titleless page the best semantic fallback.
/// </summary>
/// <remarks>
/// <para>
/// Two boundaries run through every test here. What the scan <em>saw</em> goes to
/// <c>appstate.json</c>; what the operator <em>chooses</em> about one of those cards - hiding it,
/// renaming it - goes to the per-card settings of any other card, and nothing else does. The
/// scenario's <c>appsettings.json</c> therefore carries only the two shortcuts a person typed, and a
/// test that needs the discovery to start from nothing deletes the state file rather than editing
/// the settings.
/// </para>
/// <para>
/// Findings an existing card already reaches - a Docker app's published port, or a manual shortcut
/// under its own name - are skipped, and their discovered record is dropped if an earlier scan left
/// one; the card that can say more about the service is the one that stays.
/// </para>
/// </remarks>
[Trait("Scenario", "lan")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class LanScenarioTests(LanEnvironment environment, BrowserFixture browser) : IClassFixture<LanEnvironment>
{
    const string Subnet = "10.140.0.0/28";

    const string ServiceIp = "10.140.0.2";
    const string ServiceTitle = "E2E LAN Service";

    const string DedupIp = "10.140.0.4";

    const string ShortcutIp = "10.140.0.5";

    const string ShortcutName = "E2E NAS";

    const string TitlelessIp = "10.140.0.6";

    const string TitlelessTitle = "E2E Titleless Printer";

    const string MetaIp = "10.140.0.7";

    const string MetaTitle = "E2E Meta Panel";

    /// <summary>
    /// A service whose page declares a charset name this runtime does not know ('charset=utf8').
    /// Its card can only be named by the title inside those bytes, so it is the test of a page
    /// whose Content-Type lies about how to read it.
    /// </summary>
    const string BadCharsetIp = "10.140.0.8";

    const string BadCharsetTitle = "E2E Sloppy Charset";

    const string MultiIp = "10.140.0.10";

    const int MultiPort = 8090;

    const string MultiConsoleTitle = "E2E Multi Console";

    const string MultiAdminTitle = "E2E Multi Admin";

    /// <summary>
    /// A service on 3000 — a port in the list the program ships with, and one this scenario's
    /// settings do not name. It exists to stay undiscovered.
    /// </summary>
    const string UnlistedIp = "10.140.0.11";

    const int UnlistedPort = 3000;

    /// <summary>
    /// What a scan over this subnet answers: eight open endpoints, of which the two the settings
    /// already reach (the Docker-published one and the operator's own shortcut) never become a
    /// discovered card.
    /// </summary>
    const int FoundEndpoints = 8;

    const int DiscoveredCards = 6;

    [Fact]
    public async Task Scan_lan_adds_the_discovered_service_as_a_lan_card()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        await apps.ScanLanAsync(Subnet);
        await apps.ScanCompleteNotification
            .GetByText($"Found {FoundEndpoints} services and added {DiscoveredCards} new.", new LocatorGetByTextOptions { Exact = true })
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        var app = await WaitForLanAppAsync(ServiceIp, enrichedTitle: ServiceTitle);

        app.GetProperty("key").GetString().Should().Be($"Lan:{ServiceIp}:80", "because a discovered card is keyed by the endpoint it opens");
        app.GetProperty("source").GetString().Should().Be("lan", "because the card came from a LAN scan");
        app.GetProperty("displayName").GetString().Should().Be(ServiceTitle, "because the card is enriched with the page title");
        app.GetProperty("url").GetString().Should().Be($"http://{ServiceIp}", "because the service is discovered on port 80");
        app.GetProperty("icon").ValueKind.Should().Be(JsonValueKind.Null, "because the demo service serves no favicon");

        // A service the scan just found is a card the dashboard had not seen, which is exactly what the
        // 'new' tag means - the observation is made of card keys, not of how a card came to exist.
        app.GetProperty("isNew").GetBoolean()
            .Should().BeTrue("because a card discovered after the baseline is tagged like any new card");

        await apps.NewTag(ServiceTitle).WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = AppsPage.StateChangeTimeoutMs });
    }

    [Fact]
    public async Task Scan_lan_records_what_it_saw_in_its_own_file_and_not_in_the_settings()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        await apps.ScanLanAsync(Subnet);
        await WaitForLanAppAsync(ServiceIp, enrichedTitle: ServiceTitle);

        // The record: the endpoint, the url that opens it, and what reaching it showed.
        using var state = JsonDocument.Parse(await ReadAppStateAsync());
        var record = FindMember(state.RootElement, "LanCards", $"Lan:{ServiceIp}:80");

        record.GetProperty("Url").GetString().Should().Be($"http://{ServiceIp}");
        record.GetProperty("Title").GetString().Should().Be(ServiceTitle);

        // The settings file stays what a person wrote: the two shortcuts they typed, and no word of
        // what the scan saw. That is the difference between the two files.
        using var settings = await environment.ReadSettingsDocumentAsync(TestContext.Current.CancellationToken);
        var shortcutNames = settings.RootElement
            .GetProperty("DockerUI")
            .GetProperty("Shortcuts")
            .EnumerateArray()
            .Select(shortcut => shortcut.GetProperty("Name").GetString())
            .ToList();

        shortcutNames.Should().NotContain(ServiceIp, "because a discovered service is not a shortcut anyone added");
        FindDescendantName(settings.RootElement, "LanCards").Should().BeEmpty("because the state file is the only one that records a scan");

        var settingsText = settings.RootElement.GetRawText();
        settingsText.Should().NotContain(ServiceTitle, "because a page title is something the dashboard saw, not something the operator chose");
    }

    [Fact]
    public async Task Scan_lan_skips_services_already_exposed_by_a_docker_app()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        await apps.ScanLanAsync(Subnet);
        // The scan finds all eight endpoints but adds a card for six: the demo, the titleless one,
        // the meta one, the one with the unusable charset and both services on the multi-port host.
        // The published one is already reachable as a Docker app, and the nas is the operator's own
        // shortcut.
        await apps.ScanCompleteNotification
            .GetByText($"Found {FoundEndpoints} services and added {DiscoveredCards} new.", new LocatorGetByTextOptions { Exact = true })
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        using var document = JsonDocument.Parse(await GetAppsJsonAsync());
        document.RootElement.EnumerateArray()
            .Should().NotContain(app => app.GetProperty("name").GetString() == DedupIp,
                "because the scan must not add a card for what a Docker app already exposes");
    }

    [Fact]
    public async Task Scan_lan_skips_hosts_the_user_already_shortcutted_by_name()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        await apps.ScanLanAsync(Subnet);
        await apps.WaitForAppAsync(ShortcutName);

        // The service answers on 10.140.0.5:80, so the scan finds it, but the user's own
        // shortcut already opens that address: no second, ip-named card for the same host.
        using var document = JsonDocument.Parse(await GetAppsJsonAsync());
        var cards = document.RootElement.EnumerateArray().ToList();

        cards.Should().NotContain(app => app.GetProperty("name").GetString() == ShortcutIp,
            "because the address is already a shortcut, whatever the shortcut is called");
        cards.Should().ContainSingle(app => app.GetProperty("name").GetString() == ShortcutName)
            .Which.GetProperty("source").GetString().Should().Be("shortcut", "because the user-made shortcut stays as it is");
    }

    [Fact]
    public async Task A_shortcut_over_a_discovered_endpoint_takes_the_card_and_gives_it_back()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        await apps.ScanLanAsync(Subnet);
        await WaitForLanAppAsync(ServiceIp, enrichedTitle: ServiceTitle);

        try
        {
            // The operator names this service themselves. From here their shortcut is the card for
            // that address, and the discovered record for it is dropped rather than kept as an
            // address-named twin - which is why the scan is asked for directly: this is the rule the
            // scan implements, and a dialog click would only test the same thing slower.
            await CreateShortcutAsync("E2E Front Door", $"http://{ServiceIp}");
            await ScanViaApiAsync(Subnet);
            await apps.WaitForAppAsync("E2E Front Door");

            using (var visible = JsonDocument.Parse(await GetAppsJsonAsync()))
            {
                visible.RootElement.EnumerateArray()
                    .Should().NotContain(app => app.GetProperty("key").GetString() == $"Lan:{ServiceIp}:80",
                        "because the address is already one card away, under the name the operator chose");
            }

            using (var state = JsonDocument.Parse(await ReadAppStateAsync()))
            {
                Records(state.RootElement, "LanCards")
                    .Should().NotContain(record => record.GetProperty("Key").GetString() == $"Lan:{ServiceIp}:80",
                        "because a scan drops the record of what something else now shows");
            }

            // Deleting the shortcut takes the address back: the next scan discovers it again. Only the
            // settings are permanent - a record follows what is actually reachable.
            await DeleteShortcutAsync("E2E Front Door");
            await ScanViaApiAsync(Subnet);
            await WaitForLanAppAsync(ServiceIp, enrichedTitle: ServiceTitle);
        }
        finally
        {
            // A failed assertion must not leave this shortcut in the settings file: the next test's
            // scan would honour it and skip the address, and its failure would read as a bug in the
            // scan. The two shortcuts the scenario ships with are its own fixture and stay.
            await DeleteShortcutAsync("E2E Front Door");
        }
    }

    [Fact]
    public async Task Scan_lan_names_a_titleless_card_by_its_page_heading()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // The demo page carries no <title>: the card must take the first heading — the
        // best semantic name on that page — not the ip and not the weaker site-name meta.
        await apps.ScanLanAsync(Subnet);
        var app = await WaitForLanAppAsync(TitlelessIp, enrichedTitle: TitlelessTitle);

        app.GetProperty("source").GetString().Should().Be("lan", "because the scan created the card");
        app.GetProperty("displayName").GetString().Should().Be(TitlelessTitle, "because a titleless page is named by its heading");
        app.GetProperty("url").GetString().Should().Be($"http://{TitlelessIp}", "because the service is discovered on port 80");
    }

    [Fact]
    public async Task Scan_lan_names_a_titleless_card_by_its_meta_title()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // This page carries an og:title meta next to its <h1>, and no <title>: the meta
        // names the service itself while the heading names a page of it, so the meta wins
        // over the heading - the order the enricher documents.
        await apps.ScanLanAsync(Subnet);
        var app = await WaitForLanAppAsync(MetaIp, enrichedTitle: MetaTitle);

        app.GetProperty("source").GetString().Should().Be("lan", "because the scan created the card");
        app.GetProperty("displayName").GetString().Should().Be(MetaTitle, "because a meta title outranks the page heading");
    }

    [Fact]
    public async Task Scan_lan_names_a_card_whose_page_declares_a_charset_it_cannot_read()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // This page answers with 'Content-Type: text/html; charset=utf8' - a charset name the
        // runtime does not know, though browsers accept it. Reading the page as a string fails on
        // that one header, and a scan that stops there leaves an ip-named card with no icon: the
        // title is in the bytes the header only claims to describe, so the card takes it.
        await apps.ScanLanAsync(Subnet);
        var app = await WaitForLanAppAsync(BadCharsetIp, enrichedTitle: BadCharsetTitle);

        app.GetProperty("source").GetString().Should().Be("lan", "because the scan created the card");
        app.GetProperty("displayName").GetString().Should().Be(BadCharsetTitle, "because an unusable charset name does not make the page unreadable");
        app.GetProperty("url").GetString().Should().Be($"http://{BadCharsetIp}", "because the service is discovered on port 80");

        // The same title in the record of that endpoint: what the scan saw there is what it writes,
        // not what its reader gave up on.
        using var state = JsonDocument.Parse(await ReadAppStateAsync());
        FindMember(state.RootElement, "LanCards", $"Lan:{BadCharsetIp}:80")
            .GetProperty("Title").GetString().Should().Be(BadCharsetTitle, "because the page did name itself, and the scan read it");
    }

    [Fact]
    public async Task Scan_lan_adds_a_card_for_every_service_on_one_host()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        // One machine, two web services on two probed ports. A host is not a service: both
        // endpoints need their own card, and the non-default one says so in its name the same
        // way its url does. The first open port only was the old behaviour, which hid one.
        await apps.ScanLanAsync(Subnet);
        var console = await WaitForLanAppAsync(MultiIp, enrichedTitle: MultiConsoleTitle);
        var admin = await WaitForLanAppAsync($"{MultiIp}:{MultiPort}", enrichedTitle: MultiAdminTitle);

        console.GetProperty("url").GetString().Should().Be($"http://{MultiIp}",
            "because a service on the scheme's own port is named by the bare address");
        admin.GetProperty("url").GetString().Should().Be($"http://{MultiIp}:{MultiPort}",
            "because the second service on that host keeps its port, which is the only thing telling them apart");
        admin.GetProperty("key").GetString().Should().Be($"Lan:{MultiIp}:{MultiPort}",
            "because the endpoint, not the host, is the identity");
        admin.GetProperty("source").GetString().Should().Be("lan", "because both cards came from the same scan");
    }

    [Fact]
    public async Task Scan_lan_probes_only_the_ports_the_settings_name()
    {
        // The fixture's seventh service answers on 3000: a port in the list the program ships with, and
        // one this scenario's settings do not name. It exists to stay invisible. A configured array used
        // to be merged into the built-in one instead of replacing it, so every built-in port past the end
        // of what the operator wrote was probed anyway — and nothing else in this scenario could see it,
        // because every other service sits on a declared port.
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        await apps.ScanLanAsync(Subnet);
        // The same counts as every other scan here: an extra probed port would have made this
        // 'Found 9 services and added 7 new', and this assertion is the reason the one below is needed
        // at all.
        await apps.ScanCompleteNotification
            .GetByText($"Found {FoundEndpoints} services and added {DiscoveredCards} new.", new LocatorGetByTextOptions { Exact = true })
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        using var document = JsonDocument.Parse(await GetAppsJsonAsync());
        document.RootElement.EnumerateArray()
            .Should().NotContain(app => app.GetProperty("key").GetString() == $"Lan:{UnlistedIp}:{UnlistedPort}",
                "because a port the settings do not name is not probed");

        using var state = JsonDocument.Parse(await ReadAppStateAsync());
        Records(state.RootElement, "LanCards")
            .Should().NotContain(record => record.GetProperty("Key").GetString() == $"Lan:{UnlistedIp}:{UnlistedPort}",
                "because the scan never reached that endpoint, so there is nothing to record about it");
    }

    [Fact]
    public async Task A_second_scan_adds_nothing_and_records_each_endpoint_once()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        await apps.ScanLanAsync(Subnet);
        // Through the api, so the first scan has really written its records before the second one is
        // asked to add nothing: the grid this page was loaded into can still show an earlier scan's
        // cards, and a heading there proves nothing about what the dashboard holds now.
        await WaitForLanAppAsync(ServiceIp, ServiceTitle);

        await apps.ScanLanAsync(Subnet);
        await apps.ScanCompleteNotification
            .GetByText($"Found {FoundEndpoints} services and added 0 new.", new LocatorGetByTextOptions { Exact = true })
            .WaitForAsync(new LocatorWaitForOptions { Timeout = AppsPage.StateChangeTimeoutMs });

        // Re-finding an endpoint updates its record, it does not add a second one: the record is
        // keyed by the endpoint, and a scan that changes nothing must leave the file as it was.
        using var state = JsonDocument.Parse(await ReadAppStateAsync());
        Records(state.RootElement, "LanCards").Should().HaveCount(DiscoveredCards, "because each endpoint has one record");
    }

    [Fact]
    public async Task Hiding_a_discovered_card_is_a_setting_and_survives_the_next_scan()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        await apps.ScanLanAsync(Subnet);
        // Waited for by its key through the api, not by its title in the grid: the page was open
        // while the earlier cards still existed, so a grid heading can be the previous scan's. The
        // card whose setting this test changes is the one the dashboard currently lists.
        await WaitForLanAppAsync(ServiceIp, ServiceTitle);

        await SetCardVisibilityAsync($"Lan:{ServiceIp}:80", hidden: true);
        await WaitForCardGoneAsync($"Lan:{ServiceIp}:80");

        // Hidden is the operator's choice, so it is in the settings like any other card's - and the
        // record the scan wrote is untouched by it.
        using var settings = await environment.ReadSettingsDocumentAsync(TestContext.Current.CancellationToken);
        FindMember(settings.RootElement, "Apps", $"Lan:{ServiceIp}:80")
            .GetProperty("Hidden").GetBoolean().Should().BeTrue("because hiding a card is a setting for that card");

        using (var state = JsonDocument.Parse(await ReadAppStateAsync()))
        {
            FindMember(state.RootElement, "LanCards", $"Lan:{ServiceIp}:80")
                .TryGetProperty("Hidden", out _).Should().BeFalse("because the state file records what was seen, never what was chosen");
        }

        // The next scan re-finds the endpoint and rewrites its record. The card stays hidden: the
        // discovery and the choice are different facts and neither overwrites the other.
        await apps.ScanLanAsync(Subnet);

        using var visible = JsonDocument.Parse(await GetAppsJsonAsync());
        visible.RootElement.EnumerateArray()
            .Should().NotContain(app => app.GetProperty("key").GetString() == $"Lan:{ServiceIp}:80",
                "because the scan re-found the service, it did not undo the operator's choice");

        using var hidden = JsonDocument.Parse(await GetHiddenAppsJsonAsync());
        hidden.RootElement.EnumerateArray()
            .Should().Contain(app => app.GetProperty("key").GetString() == $"Lan:{ServiceIp}:80",
                "because a hidden discovered card is listed with the other hidden cards");
    }

    [Fact]
    public async Task Renaming_a_discovered_card_is_a_setting_and_leaves_the_record_alone()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        await apps.ScanLanAsync(Subnet);
        await WaitForLanAppAsync(ServiceIp, enrichedTitle: ServiceTitle);

        // A discovered card has no shortcut record to rename: a name for it is a card setting, the
        // same one a runtime card's Edit writes.
        await SetCardSettingsAsync($"Lan:{ServiceIp}:80", """{"displayName":"Front Door"}""");
        apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("Front Door");

        using var document = JsonDocument.Parse(await GetAppsJsonAsync());
        var card = document.RootElement.EnumerateArray()
            .Single(app => app.GetProperty("key").GetString() == $"Lan:{ServiceIp}:80");

        card.GetProperty("displayName").GetString().Should().Be("Front Door", "because the operator named the card");
        card.GetProperty("name").GetString().Should().Be(ServiceIp, "because the endpoint stays what the card is named by");

        using var state = JsonDocument.Parse(await ReadAppStateAsync());
        FindMember(state.RootElement, "LanCards", $"Lan:{ServiceIp}:80")
            .GetProperty("Title").GetString().Should().Be(ServiceTitle, "because the page's own title is what was observed, unchanged by a choice");
    }

    [Fact]
    public async Task Scanned_card_offers_rescan_and_no_delete()
    {
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await ResetDiscoveryAsync();

        await apps.ScanLanAsync(Subnet);

        // The card is waited for by key through the api first: the page this menu is opened on was
        // loaded before the reset, so only the api can say this scan's card is there.
        await WaitForLanAppAsync(ServiceIp, ServiceTitle);

        // The card appears under its enriched (page title) name.
        await apps.WaitForAppAsync(ServiceTitle);

        // Its card menu re-checks what the endpoint shows; there is no record to delete, because the
        // service is a card because something answers on that port - the way to lose it is to hide it.
        var menu = await apps.OpenCardMenuAsync(ServiceTitle);
        (await AppsPage.MenuItem(menu, "Rescan").CountAsync())
            .Should().Be(1, "because a discovered card can be re-checked");
        (await AppsPage.MenuItem(menu, "Delete").CountAsync())
            .Should().Be(0, "because a discovered card is not a record anyone added");

        await apps.RescanLanAsync(ServiceTitle);
        await apps.WaitForAppAsync(ServiceTitle);
    }

    /// <summary>
    /// Puts the discovery back where a fresh dashboard would be: no record of any scan, and no
    /// choice about a card a scan made. The state file is read from disk on every request, so
    /// deleting it is enough for what was seen. What was chosen (hidden, renamed) is a per-card
    /// setting and survives a scan by design, so it is cleared through the same endpoints that
    /// wrote it - while the records still exist, because a card that is not listed cannot have
    /// its settings changed. Editing the fixture by hand would be editing a file the run rewrites.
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
    /// Waits for the ip-named card, and for its enrichment when an <paramref name="enrichedTitle"/>
    /// is given: the scan records the endpoint and what its page showed in one write, so the name is
    /// what proves the card was enriched rather than merely listed.
    /// </summary>
    async Task<JsonElement> WaitForLanAppAsync(string ip, string? enrichedTitle = null)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var deadline = DateTime.UtcNow.AddSeconds(90);

        while (true)
        {
            using var document = JsonDocument.Parse(await GetAppsJsonAsync());
            var match = document.RootElement.EnumerateArray()
                .FirstOrDefault(app =>
                    app.GetProperty("name").GetString() == ip &&
                    (enrichedTitle is null || app.GetProperty("displayName").GetString() == enrichedTitle));

            if (match.ValueKind == JsonValueKind.Object)
                return match.Clone();

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException(
                    enrichedTitle is null
                        ? $"The LAN scan did not add the {ip} service."
                        : $"The {ip} card was never enriched with the title '{enrichedTitle}'.");

            await Task.Delay(500, cancellationToken);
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

    /// <summary>Waits until the card with this key is no longer in the grid (hidden, removed or dropped).</summary>
    async Task WaitForCardGoneAsync(string appKey)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (true)
        {
            using var document = JsonDocument.Parse(await GetAppsJsonAsync());

            if (document.RootElement.EnumerateArray().All(app => app.GetProperty("key").GetString() != appKey))
                return;

            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"The {appKey} card is still listed.");

            await Task.Delay(250, cancellationToken);
        }
    }

    async Task CreateShortcutAsync(string name, string url)
    {
        using var client = new HttpClient();
        using var content = new StringContent(
            "{\"name\":" + JsonSerializer.Serialize(name) + ",\"url\":" + JsonSerializer.Serialize(url) + "}",
            System.Text.Encoding.UTF8,
            "application/json");
        var response = await client.PostAsync(new Uri(environment.BaseUrl, "api/shortcuts/"), content, TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
    }

    async Task DeleteShortcutAsync(string name)
    {
        using var client = new HttpClient();
        var response = await client.DeleteAsync(
            new Uri(environment.BaseUrl, $"api/shortcuts?name={Uri.EscapeDataString(name)}"),
            TestContext.Current.CancellationToken);

        // A cleanup call that finds nothing to delete has succeeded; throwing here would hide the
        // failure the test is actually reporting.
        if (response.StatusCode != HttpStatusCode.NotFound)
            response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Runs a scan over the subnet through the api - the same endpoint the dialog calls. Tests whose
    /// subject is what a scan records use this instead of the menu: the claim is about the server, and
    /// one fewer click is one fewer way to be testing the dialog by accident.
    /// </summary>
    async Task ScanViaApiAsync(string subnet)
    {
        using var client = new HttpClient();
        using var content = new StringContent(
            "{\"subnet\":" + JsonSerializer.Serialize(subnet) + "}", System.Text.Encoding.UTF8, "application/json");
        var response = await client.PostAsync(new Uri(environment.BaseUrl, "api/lan/scan"), content, TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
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

    async Task<string> GetAppsJsonAsync()
    {
        using var client = new HttpClient();
        return await client.GetStringAsync(new Uri(environment.BaseUrl, "api/apps"), TestContext.Current.CancellationToken);
    }

    async Task<string> GetHiddenAppsJsonAsync()
    {
        using var client = new HttpClient();
        return await client.GetStringAsync(new Uri(environment.BaseUrl, "api/apps/hidden"), TestContext.Current.CancellationToken);
    }

    /// <summary>The state file the running dashboard writes: what it observed, never what it chose.</summary>
    async Task<string> ReadAppStateAsync() =>
        await environment.ReadAppStateAsync(TestContext.Current.CancellationToken)
            ?? throw new InvalidOperationException("The dashboard has not written an app state file.");

    /// <summary>
    /// The entry of either persisted file's per-card list that names this card - the settings file's
    /// ('DockerUI:Apps') or the state file's ('LanCards'). Which file a value belongs to is the very
    /// thing these tests tell apart, so the lookup takes the file as an argument and nothing else.
    /// </summary>
    static JsonElement FindMember(JsonElement documentRoot, string listName, string cardKey) =>
        ScenarioSettingsJson.EntryFor(documentRoot, listName, cardKey);

    static IReadOnlyList<JsonElement> Records(JsonElement documentRoot, string listName) =>
        ScenarioSettingsJson.Records(documentRoot, listName);

    /// <summary>Every property name equal to <paramref name="name"/> anywhere in the document.</summary>
    static List<string> FindDescendantName(JsonElement element, string name)
    {
        var found = new List<string>();

        if (element.ValueKind != JsonValueKind.Object)
        {
            if (element.ValueKind == JsonValueKind.Array)
                found.AddRange(element.EnumerateArray().Select(entry => FindDescendantName(entry, name)).SelectMany(list => list));

            return found;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                found.Add(property.Name);

            found.AddRange(FindDescendantName(property.Value, name));
        }

        return found;
    }
}
