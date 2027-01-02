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
/// the read-write settings mount. The dashboard also runs here with an unwritable scratch
/// directory (<c>$TMPDIR</c>): nothing it writes goes through it, which is the only way this suite
/// can tell a key ring that holds keys from one that never holds any.
/// </summary>
[Trait("Scenario", "state-path")]
[Collection(nameof(E2eCollectionFixture))]
public sealed class StatePathScenarioTests(StatePathEnvironment environment) : IClassFixture<StatePathEnvironment>
{
    /// <summary>The state directory this scenario's settings name, and the volume mounted on it.</summary>
    const string StateDirectory = "/var/lib/dockerui";

    /// <summary>Where the state files were before this setting existed.</summary>
    const string ApplicationDirectory = "/app";

    /// <summary>The key ring, under the state directory this scenario's settings name.</summary>
    const string KeyRingDirectory = "/var/lib/dockerui/data-protection";

    /// <summary>
    /// The name a stored key is written under, and the suffix a key carries while it is still
    /// being written. The e2e project does not reference the api assembly, so these names are
    /// repeated here rather than imported - the same reason <c>AppStateFileName</c> is.
    /// </summary>
    const string KeyNamePrefix = "key-";
    const string PartialKeySuffix = ".partial";

    [Fact]
    public async Task The_state_files_are_written_in_the_directory_the_settings_name()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // When
        // The key ring's directory is created during the boot, before any request can need a key,
        // so its presence under the configured path is the observable answer to 'which directory
        // was this deployment told to use' - and its absence from /app is the other half.
        var state = await environment.ListDashboardDirectoryAsync(StateDirectory, cancellationToken);

        // Then: the key ring sits under the path the settings name
        state.Should().NotBeNull(
                $"because '{StateDirectory}' is what 'DockerUI:DataPath' names, and the boot creates it")
            .And.Contain("data-protection",
                "because the keys that sign a session cookie are kept with the rest of the state");

        // Then: nothing of it is left beside the application
        var application = await environment.ListDashboardDirectoryAsync(ApplicationDirectory, cancellationToken);

        application.Should().NotBeNull().And.NotContain("data-protection",
            "because the state no longer lives beside the application, where a recreate would drop it");
    }

    [Fact]
    public async Task The_key_ring_holds_a_key_this_boot_wrote_and_nothing_half_written()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // Given
        // The directory exists because the boot creates it - that is the first test's question. This one
        // asks the next: can a boot put a key in it. Data protection's own repository writes each key
        // through the system temporary directory and only copies it here, so naming a writable directory
        // did not decide where that write happened, and a key it could not store is a log line rather
        // than an error. A key in this directory is the only observable answer, and it is the write that
        // lets a person stay signed in across a restart.
        //
        // Two things keep this from reading whatever happens to be lying around:
        // - The scenario hands the app an unwritable scratch directory (its compose file's APP_TMPDIR),
        //   which is exactly where the older code's write failed. Against an image built before that
        //   change this directory answers 'total 0' and the log answers "Read-only file system :
        //   '/opt/no-tmp/'"; against this tree it holds a key.
        // - The ring is cleared and the dashboard restarted, because this scenario's state volume
        //   outlives 'compose down'. A key an earlier run left there satisfies the assertion with
        //   nothing written by this boot - the first version of this test passed that way on a tree
        //   that stored no key at all, which is how it was found to be asserting nothing.
        await environment.ClearDashboardDirectoryAsync(KeyRingDirectory, cancellationToken);
        await environment.RestartDashboardAsync(cancellationToken);

        // When
        using var client = new HttpClient { BaseAddress = environment.BaseUrl };
        // Then: the dashboard still serves the grid with no writable scratch directory
        using (var response = await client.GetAsync(new Uri("api/apps", UriKind.Relative), cancellationToken))
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK,
                "because a dashboard whose scratch directory cannot be written still serves the grid");
        }

        // Then: the ring holds a key this boot wrote and nothing half-written
        var ring = await environment.ListDashboardDirectoryAsync(KeyRingDirectory, cancellationToken);

        ring.Should().NotBeNull($"because '{KeyRingDirectory}' is where the boot puts the ring");

        ring!.Should().Contain(name => name.StartsWith(KeyNamePrefix, StringComparison.Ordinal),
                "because a ring that stays empty signs every session with a new key, and nothing " +
                "in the dashboard would say so")
            .And.NotContain(name => name.EndsWith(PartialKeySuffix, StringComparison.Ordinal),
                "because a key is renamed onto its final name inside this directory, so a name is " +
                "never seen half-written");
    }

    [Fact]
    public async Task A_settings_save_writes_its_temporary_file_in_the_state_directory_and_leaves_nothing_behind()
    {
        // Given
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = new HttpClient { BaseAddress = environment.BaseUrl };

        // A save is the write that needs a scratch directory: the new content is written to a
        // temporary file and its bytes copied onto the settings file, because a rename cannot
        // cross the bind mount. The temporary file lives in the state directory now, so this
        // round trip fails if that directory cannot be written - which is exactly what an
        // image that stopped creating it would produce.
        // When: a shortcut is created, which is a settings save
        using (var body = new StringContent(
                """{"name":"State Path Save","url":"https://example.com/state-path"}""",
                Encoding.UTF8,
                "application/json"))
        {
            using var created = await client.PostAsync(new Uri("api/shortcuts", UriKind.Relative), body, cancellationToken);
            // Then: the save is accepted
            created.StatusCode.Should().Be(HttpStatusCode.OK, "because the shortcut is stored");
        }

        try
        {
            // Then: the card the save made answers with the url it was given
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

        // Then: the state directory keeps no temporary file
        (await environment.ListDashboardDirectoryAsync(StateDirectory, cancellationToken))
            .Should().NotBeNull().And.NotContain("appsettings.save.tmp",
                "because the temporary file is written in the state directory and removed after the copy");

        // Then: and none is left beside the settings file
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
