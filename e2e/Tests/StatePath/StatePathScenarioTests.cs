using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using E2E.Environments;
using E2E.Playwright;
using Xunit;

namespace E2E.Tests.StatePath;

/// <summary>
/// End-to-end coverage for a deployment that names its own state directory ('DockerUI:DataPath').
/// The files kept there are the ones the dashboard writes for itself - the key ring that signs a
/// session cookie, and the app state - and their whole value is that they outlive the container,
/// so the deployment gives them a volume. What these tests hold: the state really is written
/// under the configured path (not next to the application, which is where it used to be), the
/// volume is usable by the dashboard's user (the image creates and owns the directory, and
/// without that an empty volume comes up root-owned and nothing is ever written), and a settings
/// save still works when its temporary file is written in the state directory rather than beside
/// the read-write settings mount.
/// </summary>
[Trait("Scenario", "state-path")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class StatePathScenarioTests(StatePathEnvironment environment) : IClassFixture<StatePathEnvironment>
{
    /// <summary>The state directory this scenario's settings name, and the volume mounted on it.</summary>
    const string StateDirectory = "/var/lib/dockerui";

    /// <summary>Where the state files were before this setting existed.</summary>
    const string ApplicationDirectory = "/app";

    [Fact]
    public async Task The_state_files_are_written_in_the_directory_the_settings_name()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // The key ring's directory is created during the boot, before any request can need a key,
        // so its presence under the configured path is the observable answer to 'which directory
        // was this deployment told to use' - and its absence from /app is the other half.
        var state = await environment.ListDashboardDirectoryAsync(StateDirectory, cancellationToken);

        state.Should().NotBeNull(
                $"because '{StateDirectory}' is what 'DockerUI:DataPath' names, and the boot creates it")
            .And.Contain("data-protection",
                "because the keys that sign a session cookie are kept with the rest of the state");

        var application = await environment.ListDashboardDirectoryAsync(ApplicationDirectory, cancellationToken);

        application.Should().NotBeNull().And.NotContain("data-protection",
            "because the state no longer lives beside the application, where a recreate would drop it");
    }

    [Fact]
    public async Task A_settings_save_writes_its_temporary_file_in_the_state_directory_and_leaves_nothing_behind()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new HttpClient { BaseAddress = environment.BaseUrl };

        // A save is the write that needs a scratch directory: the new content is written to a
        // temporary file and its bytes copied onto the settings file, because a rename cannot
        // cross the bind mount. The temporary file lives in the state directory now, so this
        // round trip fails if that directory cannot be written - which is exactly what an
        // image that stopped creating it would produce.
        using (var body = new StringContent(
                """{"name":"State Path Save","url":"https://example.com/state-path"}""",
                Encoding.UTF8,
                "application/json"))
        {
            using var created = await client.PostAsync(new Uri("api/shortcuts", UriKind.Relative), body, cancellationToken);
            created.StatusCode.Should().Be(HttpStatusCode.OK, "because the shortcut is stored");
        }

        try
        {
            using var list = await client.GetAsync(new Uri("api/apps", UriKind.Relative), cancellationToken);
            list.EnsureSuccessStatusCode();

            using var document = JsonDocument.Parse(await list.Content.ReadAsStringAsync(cancellationToken));
            FindCard(document.RootElement, "Shortcut:State Path Save")
                .GetProperty("url").GetString()
                .Should().Be("https://example.com/state-path", "because the settings file was rewritten through the state directory");
        }
        finally
        {
            using var deleted = await client.DeleteAsync(
                new Uri("api/shortcuts?name=State%20Path%20Save", UriKind.Relative), cancellationToken);
            deleted.StatusCode.Should().Be(HttpStatusCode.NoContent, "because the fixture is left as it was found");
        }

        (await environment.ListDashboardDirectoryAsync(StateDirectory, cancellationToken))
            .Should().NotBeNull().And.NotContain("appsettings.save.tmp",
                "because the temporary file is written in the state directory and removed after the copy");

        (await environment.ListDashboardDirectoryAsync(ApplicationDirectory, cancellationToken))
            .Should().NotBeNull().And.NotContain("appsettings.save.tmp",
                "because it is no longer written next to the settings file, which is what leaves a " +
                "read-only settings mount a possible deployment");
    }

    /// <summary>The one card list entry with this card key.</summary>
    static JsonElement FindCard(JsonElement apps, string key)
    {
        foreach (var card in apps.EnumerateArray())
        {
            if (string.Equals(card.GetProperty("key").GetString(), key, StringComparison.Ordinal))
                return card;
        }

        throw new TimeoutException($"The card '{key}' was not in the app list.");
    }
}
