using System.Text.Json;
using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Xunit;

namespace E2E.Tests.Basic;

/// <summary>
/// The dashboard knows which build it is, and says so. A beta image is published as
/// <c>version-beta.N</c> and pinned by tag in a deployment's compose file, so the running
/// process has to be able to name its own version: the settings endpoint reports it and the
/// dashboard menu shows it. That is the whole point of a beta channel - being able to tell
/// what you are testing.
/// </summary>
[Trait("Scenario", "basic")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class VersionScenarioTests(BasicEnvironment environment, BrowserFixture browser) : IAsyncLifetime
{
    /// <summary>
    /// Starts and ends each test from the settings the environment was brought up with. That
    /// environment is a collection fixture - one dashboard and its demo stacks for the whole run -
    /// and its settings file is a fixture tracked in git, so a test that changed one and never put it
    /// back would change it for every test that follows. See <see cref="ScenarioStateGuard"/>.
    /// </summary>
    public ValueTask InitializeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() =>
        ScenarioStateGuard.ResetAsync(environment, TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_dashboard_reports_its_build_version_in_the_api_and_the_menu()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;

        // When: the settings endpoint is asked which build it is
        using var client = new HttpClient();
        var settingsJson = await client.GetStringAsync(
            new Uri(environment.BaseUrl, "api/settings"),
            cancellationToken);

        // Then: it names a real version, in the shape the release flow produces
        using var document = JsonDocument.Parse(settingsJson);
        var version = document.RootElement.GetProperty("version").GetString();

        version.Should()
            .NotBeNullOrWhiteSpace("because the settings response always names the build")
            .And.NotBe("unknown", "because the image is built from a project that sets <Version>");

        // Semver with an optional prerelease suffix: the release path yields "0.1.0" from the
        // csproj, a beta yields "0.1.0-beta.3" from the build arg. Anything that stops matching
        // this is a version the release flow would refuse to tag, so the shape is asserted here.
        version.Should().MatchRegex("^[0-9]+\\.[0-9]+\\.[0-9]+(-[0-9A-Za-z.-]+)?$");

        // Given
        await using var context = await browser.NewContextAsync(environment);
        var page = new AppsPage(await context.NewPageAsync());
        await page.LoadAsync(environment.BaseUrl);
        await page.WaitForAppAsync("web-stack");

        // When: the dashboard menu is opened
        // The same string, in the menu: a person testing a beta pin reads it off the screen
        // instead of running `docker image inspect`.
        var menu = await page.OpenDashboardMenuAsync();
        // Then: the menu shows the same version the api reported
        (await AppsPage.MenuItem(menu, $"Version {version}").CountAsync())
            .Should().Be(1, $"because the dashboard shows the version the API reports ({version})");
    }
}
