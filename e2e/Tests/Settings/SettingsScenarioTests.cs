using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using E2E.Api;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using Xunit;

namespace E2E.Tests.Settings;

/// <summary>
/// End-to-end tests against a DockerUI instance configured with per-app settings:
/// hidden apps, custom order, the Icons image mapping, the dockerui.icon label,
/// per-app Url/Icon/Color overrides, the icon hues the app derives instead, and a 'Name' key
/// left from an older deployment, which this build reads nothing from.
/// </summary>
[Trait("Scenario", "settings")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class SettingsScenarioTests(SettingsEnvironment environment, BrowserFixture browser) : IClassFixture<SettingsEnvironment>
{
    // The 'DockerUI:Apps.Docker:custom.Color' value scenarios/settings/appsettings.json
    // configures (per-card settings are keyed by card key), and the highest hue the settings
    // validator accepts (DockerUISettingsValidator.MaxIconHue).
    const string ConfiguredCard = "Docker:custom";
    const int ConfiguredColor = 42;
    const int MaxIconHue = 359;
    [Fact]
    public async Task Hidden_apps_are_not_shown()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("alpha");

        // Then: the two cards the settings hide are not on the page
        // The card key here is the compose project name as the daemon reports it, which is the
        // scenario's directory name lower-cased: a settings entry that does not spell the key the
        // runtime uses hides nothing, and the assertion below would pass for the wrong reason.
        (await apps.Card("dockerui").CountAsync()).Should().Be(0, "because 'Docker:dockerui' is hidden in the settings");
        (await apps.Card("settings").CountAsync()).Should().Be(0, "because the dashboard's own stack is hidden by default");
    }

    [Fact]
    public async Task Order_setting_controls_card_order()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // The last card in the expected order; waiting for it guarantees the full list is loaded.
        await apps.WaitForAppAsync("gamma");

        var expectedOrder = new[] { "beta", "alpha", "custom", "gamma" };

        // Then: the cards appear in the order the settings pinned
        // The dashboard also lists any compose project on the machine, so assert the relative
        // order of this scenario's apps rather than the full list.
        var names = await apps.Page.Locator("main h3").AllTextContentsAsync();
        var scenarioNames = names.Where(name => expectedOrder.Contains(name)).ToArray();
        scenarioNames.Should().Equal(expectedOrder);
    }

    [Fact]
    public async Task Icons_resolve_from_settings_label_and_catalog()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        await apps.WaitForAppAsync("alpha");
        await apps.WaitForAppAsync("gamma");
        await apps.WaitForAppAsync("custom");
        await apps.WaitForAppAsync("beta");

        // Then: each card's icon comes from the source that owns it, and the one with none falls back to its initials
        // 'alpha' runs nginx, which the Icons setting maps to an icon file.
        (await apps.CardIconImage("alpha").GetAttributeAsync("src")).Should().Be("/icons/nginx-proxy-manager.svg");

        // 'gamma' carries the dockerui.icon container label.
        (await apps.CardIconImage("gamma").GetAttributeAsync("src")).Should().Be("/icons/vaultwarden.svg");

        // 'custom' has a per-app Icon override.
        (await apps.CardIconImage("custom").GetAttributeAsync("src")).Should().Be("/icons/uptime-kuma.svg");

        // 'beta' has no icon from any source, so the card falls back to its initials.
        (await apps.CardIconImage("beta").CountAsync()).Should().Be(0);
        await apps.Card("beta").GetByText("B", new LocatorGetByTextOptions { Exact = true }).WaitForAsync();
    }

    /// <summary>
    /// A settings file written by an older deployment still carries 'Name'. This build reads nothing from
    /// it, so the scenario boots with it, the served document keeps the product name, and the settings
    /// response does not echo it. That is the whole migration this release chose not to write: the key is
    /// inert, and a fixture that keeps it is what proves no validator was added for it.
    /// </summary>
    [Fact]
    public async Task A_name_left_in_the_settings_file_does_nothing()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // Then: the page title is the product name, not the value left in the file
        // The title comes from the served document, not from the settings file: the API no longer
        // rewrites it, so a name nobody can set cannot change it.
        (await apps.Page.TitleAsync()).Should().Be("Docker UI",
            "because the product name is what the built document carries, and no setting reaches it");

        // Then: and the settings response does not echo it either
        using var client = new ScenarioApiClient(environment);
        var settings = await client.GetSettingsAsync(TestContext.Current.CancellationToken);
        settings.TryGetProperty("name", out _).Should().BeFalse(
            "because a value no client may write or read has no place on the wire");
    }

    [Fact]
    public async Task Url_override_is_used_when_opening_app()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForStateAsync("custom", AppsPage.RunningState);

        // When: the card is clicked
        var openedPage = await apps.Page.RunAndWaitForPopupAsync(() => apps.Card("custom").ClickAsync());

        // Then: the page that opens is the url the settings override names
        await openedPage.WaitForLoadStateAsync();
        openedPage.Url.Should().StartWith("http://localhost:8082", "because the settings override 'custom''s url");
        await openedPage.CloseAsync();
    }

    [Fact]
    public async Task Icon_hues_are_derived_and_never_written_back_to_settings()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new HttpClient();

        // When: the app list is asked for every card's hue
        var cards = await GetApiIconHuesAsync(client, environment.BaseUrl, cancellationToken);
        // Then: every card reports a hue in range
        cards.Should().NotBeEmpty();
        cards.Values.Should().OnlyContain(card => card.Hue >= 0 && card.Hue <= MaxIconHue);

        // Then: the configured card answers with its configured hue and every other with the derived one
        // 'Docker:custom' is the one card whose hue the scenario configures; every other card's
        // is what AppCatalog.IconHue derives from the source and card key the API itself reports,
        // so a client could compute the same colors without asking for them.
        cards.Should().ContainKey(ConfiguredCard);
        cards[ConfiguredCard].Hue.Should().Be(ConfiguredColor, "because the settings override that card's color");

        foreach (var (key, (source, hue)) in cards.Where(card => card.Key != ConfiguredCard))
            hue.Should().Be(DerivedIconHue(source, key), $"because {key}'s hue comes from its identity, not from a stored or random value");

        // Then: the same cards keep the same hue across the monitor's own polls
        // A steady dashboard rewrites nothing, so the same cards keep the same colors across
        // the monitor's own polls (the scenario polls every 2 s). Other compose projects on the
        // host appear and disappear while the suite runs, so only the shared cards are compared.
        await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
        var repeated = await GetApiIconHuesAsync(client, environment.BaseUrl, cancellationToken);

        var seenTwice = cards.Keys.Intersect(repeated.Keys).ToArray();
        seenTwice.Should().NotBeEmpty("because the scenario's own apps are listed on both calls");

        foreach (var key in seenTwice)
            repeated[key].Hue.Should().Be(cards[key].Hue, $"because {key}'s hue is derived, so it never changes between polls");

        // Then: and the settings file holds none of them
        // And the settings file stays free of them: the monitor writes its per-app state ('new'
        // flags) into the same 'Apps' section, so a persisted hue would show up here too.
        using var document = await environment.ReadSettingsDocumentAsync(cancellationToken);

        var withColor = document.RootElement
            .GetProperty("DockerUI")
            .GetProperty("Apps")
            .EnumerateArray()
            .Where(entry => entry.TryGetProperty("Color", out _))
            .Select(entry => entry.GetProperty("Key").GetString() ?? string.Empty)
            .ToArray();

        withColor.Should().BeEquivalentTo([ConfiguredCard], "because the only stored color is the one the scenario configures");
    }

    /// <summary>The source and icon hue the API reports for every card it lists, by card key.</summary>
    static async Task<Dictionary<string, (string Source, int Hue)>> GetApiIconHuesAsync(HttpClient client, Uri baseUrl, CancellationToken cancellationToken)
    {
        var response = await client.GetAsync(new Uri(baseUrl, "api/apps"), cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));

        return document.RootElement.EnumerateArray().ToDictionary(
            element => element.GetProperty("key").GetString() ?? string.Empty,
            element => (element.GetProperty("source").GetString() ?? string.Empty, element.GetProperty("color").GetInt32()));
    }

    /// <summary>
    /// The hue AppCatalog.IconHue computes, kept here deliberately: the API's answer has to
    /// follow from the public (source, card key) pair, so the test re-derives it rather than
    /// reusing an implementation detail. A change here or there is a visible identity change.
    /// </summary>
    static int DerivedIconHue(string source, string key)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"docker-ui.icon-hue.v1\0{source}\0{key}"));

        // Same big-endian read and modulo as the API: the result must not depend on the host.
        return (int)(BinaryPrimitives.ReadUInt32BigEndian(digest) % (MaxIconHue + 1));
    }
}
