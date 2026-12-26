using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Microsoft.Playwright;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// The page's own identity: the favicon in the light or dark variant the browser asked for, the product
/// name in the document title, and the theme a person chose - applied, kept across a reload, and
/// resolved against the browser's colour scheme when it is set to System.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class BrandingAndThemeTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
{
    /// <summary>
    /// Starts each test from the settings the environment was brought up with. That environment is a
    /// collection fixture - one dashboard and its demo stacks for the whole run - and the settings file
    /// is a fixture tracked in git, so a test that changed one and never put it back would change it for
    /// every test that follows. See <see cref="ScenarioStateGuard"/>.
    /// </summary>
    public ValueTask InitializeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Uses_the_logo_as_favicon_in_light_and_dark_variants()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);

        // Then: the page declares a favicon for each color scheme, and a fallback
        // The head declares one SVG favicon per color scheme, so the tab icon always
        // contrasts with the browser's theme.
        (await apps.FaviconLightLink.CountAsync()).Should().Be(1, "because the dashboard declares a favicon for light-themed browsers");
        (await apps.FaviconLightLink.GetAttributeAsync("href")).Should().Be("/favicon.svg");
        (await apps.FaviconDarkLink.CountAsync()).Should().Be(1, "because the dashboard declares a favicon for dark-themed browsers");
        (await apps.FaviconDarkLink.GetAttributeAsync("href")).Should().Be("/favicon-dark.svg");
        (await apps.FaviconIcoLink.CountAsync()).Should().Be(1, "because an ico fallback is declared for browsers without SVG support");

        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new HttpClient();

        var light = await FetchFaviconAsync(client, environment.BaseUrl, "favicon.svg", cancellationToken);
        var dark = await FetchFaviconAsync(client, environment.BaseUrl, "favicon-dark.svg", cancellationToken);

        // Then: both variants are the project's logo
        // Both variants are the project's grid logo.
        light.Should().Contain(
            "<rect x=\"8\" y=\"2.8\" width=\"8\" height=\"2.4\" />",
            "because the favicon is the project's grid logo");
        dark.Should().Contain(
            "<rect x=\"8\" y=\"2.8\" width=\"8\" height=\"2.4\" />",
            "because the favicon is the project's grid logo");

        // Then: each one uses the foreground of the theme it is for
        // Each variant uses the app's foreground for its theme, so the mark contrasts
        // the tab strip in both browser themes.
        light.Should().Contain("fill=\"#0f172a\"", "because the light variant uses the light theme's foreground");
        dark.Should().Contain("fill=\"#f8fafc\"", "because the dark variant uses the dark theme's foreground");
    }

    [Theory]
    [InlineData(ColorScheme.Light, "favicon.svg", "favicon-dark.svg")]
    [InlineData(ColorScheme.Dark, "favicon-dark.svg", "favicon.svg")]
    public async Task Requests_the_favicon_matching_the_browsers_color_scheme(
        ColorScheme colorScheme, string expectedFavicon, string otherFavicon)
    {
        // Given
        await using var context = await browser.NewContextAsync(environment, colorScheme);
        var page = await context.NewPageAsync();

        // The browser picks the icon link whose media matches its color scheme, so the
        // favicon url it actually requests proves the selection (the tab icon itself is
        // drawn by the browser UI, outside the page). Before that, it probes the
        // scheme-less /favicon.ico for the tab icon and, when served a valid image, is
        // satisfied with it and never evaluates the media attributes. Failing the probe
        // forces the fallback to the media-qualified links, so the color-scheme selection
        // becomes an observable network request.
        await page.RouteAsync("**/favicon.ico", async route =>
        {
            await route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 404,
                ContentType = "text/plain",
                Body = "not found",
            });
        });

        var requested = new RequestRecorder();
        page.Request += (_, request) => requested.Record(request.Url);

        // When: the page is loaded in that browser
        var apps = new AppsPage(page);
        await apps.LoadAsync(environment.BaseUrl);
        (await page.EvaluateAsync<bool>("() => matchMedia('(prefers-color-scheme: dark)').matches"))
            .Should()
            .Be(colorScheme == ColorScheme.Dark, "because the context emulates the given color scheme");

        // Then: the browser asks for the favicon of its own scheme
        await requested.WaitForAsync(
            expectedFavicon,
            TimeSpan.FromSeconds(30),
            TestContext.Current.CancellationToken);

        // Then: and never asks for the other variant
        // Give the browser a moment to fetch further candidates, then make sure the
        // other variant was not requested.
        await Task.Delay(2000, TestContext.Current.CancellationToken);
        requested.Urls.Should().NotContain(
            otherFavicon,
            "because only the matching color scheme's favicon is used");
    }

    /// <summary>
    /// The product name is the document title: the served file carries it and nothing replaces it. This is
    /// the guard for the name feature being gone - had only the dialog and the verb been removed, a title
    /// still injected from a settings key nobody can write would have stayed, and no other test reads a title.
    /// </summary>
    [Fact]
    public async Task Page_title_is_the_product_name()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // Then: the document title is the product name, and no setting rewrites it
        (await apps.Page.TitleAsync()).Should().Be("Docker UI",
            "because the document the dashboard serves carries the product name and no setting rewrites it");
    }

    [Fact]
    public async Task Theme_selection_applies_and_persists_across_reload()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // When: a theme is chosen from the dashboard menu
        var menu = await apps.OpenDashboardMenuAsync();
        var themeMenu = await apps.OpenGroupSubmenuAsync(menu, "Theme");
        await AppsPage.MenuItem(themeMenu, "Dark blue").ClickAsync();
        // Then: the page applies it
        (await apps.Page.Locator("html[data-theme='dark-blue']").CountAsync()).Should().Be(1);

        // When: the page is reloaded
        await apps.Page.ReloadAsync();
        // Then: the theme that was chosen is still applied
        await apps.WaitForAppAsync("web-stack");
        (await apps.Page.Locator("html[data-theme='dark-blue']").CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task System_theme_resolves_against_the_emulated_color_scheme()
    {
        // With a dark OS scheme, 'system' resolves to the dark theme and the
        // preference persists across reloads.
        // Given
        await using var darkContext = await browser.NewContextAsync(environment, ColorScheme.Dark);
        var darkApps = new AppsPage(await darkContext.NewPageAsync());
        await darkApps.LoadAsync(environment.BaseUrl);
        await darkApps.WaitForAppAsync("web-stack");

        // When: System is chosen in the theme menu
        var menu = await darkApps.OpenDashboardMenuAsync();
        var themeMenu = await darkApps.OpenGroupSubmenuAsync(menu, "Theme");
        await AppsPage.MenuItem(themeMenu, "System").ClickAsync();
        // Then: a dark scheme resolves to the dark theme
        (await darkApps.Page.Locator("html[data-theme='dark']").CountAsync()).Should().Be(1);

        // When: that page is reloaded
        await darkApps.Page.ReloadAsync();
        await darkApps.WaitForAppAsync("web-stack");
        // Then: it still resolves to the dark theme
        (await darkApps.Page.Locator("html[data-theme='dark']").CountAsync()).Should().Be(1);

        // When: the same preference is opened in a light-scheme browser
        // With a light OS scheme, the same 'system' preference resolves to light.
        await using var lightContext = await browser.NewContextAsync(environment, ColorScheme.Light);
        var lightApps = new AppsPage(await lightContext.NewPageAsync());
        await lightApps.LoadAsync(environment.BaseUrl);
        await lightApps.WaitForAppAsync("web-stack");

        var lightMenu = await lightApps.OpenDashboardMenuAsync();
        var lightThemeMenu = await lightApps.OpenGroupSubmenuAsync(lightMenu, "Theme");
        await AppsPage.MenuItem(lightThemeMenu, "System").ClickAsync();
        // Then: it resolves to the light theme instead
        (await lightApps.Page.Locator("html[data-theme='light']").CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Docker_theme_applies_the_gradient_header()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // When: the Docker theme is chosen
        var menu = await apps.OpenDashboardMenuAsync();
        var themeMenu = await apps.OpenGroupSubmenuAsync(menu, "Theme");
        await AppsPage.MenuItem(themeMenu, "Docker").ClickAsync();

        // Then: the header is drawn with the Docker gradient
        (await apps.Page.Locator("html[data-theme='docker']").CountAsync()).Should().Be(1);
        (await apps.Page
               .Locator("header")
               .EvaluateAsync<string>("(el) => getComputedStyle(el).backgroundImage"))
            .Should()
            .Contain(
                "linear-gradient",
                "because the Docker theme matches the Docker Desktop gradient bar");
    }

    [Fact]
    public async Task Docker_theme_search_field_uses_the_docker_blue()
    {
        // Given
        await using var context = await browser.NewContextAsync(environment);
        var apps = new AppsPage(await context.NewPageAsync());
        await apps.LoadAsync(environment.BaseUrl);
        await apps.WaitForAppAsync("web-stack");

        // Then: the Docker theme's search field carries the Docker blue
        var backgroundColor = await apps.Page.EvaluateAsync<string>(
            "() => { for (const sheet of document.styleSheets) { let rules; try { rules = sheet.cssRules; } catch (e) { continue; } for (const rule of rules) { if (rule.selectorText && rule.selectorText.includes('docker') && rule.selectorText.includes('search')) return rule.style.backgroundColor; } } return ''; }");

        backgroundColor
            .Should()
            .Be("rgb(28, 58, 130)", "because the Docker search field matches the Docker Desktop blue");
    }

    /// <summary>Fetches the given favicon from the dashboard and returns its SVG content.</summary>
    static async Task<string> FetchFaviconAsync(HttpClient client, Uri baseUrl, string path, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(new Uri(baseUrl, path), cancellationToken);
        response.IsSuccessStatusCode.Should().BeTrue("because the favicon is served by the dashboard");

        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        content.Should().StartWith("<svg", "because the favicon is an SVG, not a raster image");
        return content;
    }
}
