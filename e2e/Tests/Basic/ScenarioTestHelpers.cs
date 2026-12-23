using E2E.Api;
using E2E.Environments;
using Microsoft.Playwright;

namespace E2E.Tests.Basic;

/// <summary>
/// The three measurements more than one class in this folder makes and that belong to no page object or
/// API client: when a container was last started, how tall a dialog panel is, and which cards the API
/// currently lists. A test file reaches them through <c>using static</c>.
/// </summary>
static class ScenarioTestHelpers
{
    internal static async Task<string> ContainerStartedAtAsync(string containerName, CancellationToken cancellationToken)
    {
        var result = await DockerCli.EnsureSucceededAsync(
            Paths.RepoRoot,
            ["inspect", "-f", "{{.State.StartedAt}}", containerName],
            cancellationToken);
        return result.StandardOutput.Trim();
    }

    /// <summary>The dialog panel's current height in pixels.</summary>
    internal static async Task<double> DialogHeightAsync(ILocator dialog)
    {
        var box = await dialog.BoundingBoxAsync()
            ?? throw new InvalidOperationException("The dialog has no bounding box.");
        return box.Height;
    }

    /// <summary>
    /// The apps the dashboard currently lists, straight from the API: each card's key (what
    /// the order endpoint and the settings file use) next to the display name the grid shows
    /// and the source it came from, so an assertion about persisted identities stays correct
    /// when a card's title differs from what its runtime calls it.
    /// </summary>
    internal static async Task<IReadOnlyList<(string Key, string DisplayName, string Source)>> GetApiAppsAsync(
        ScenarioApiClient client, CancellationToken cancellationToken)
    {
        var appList = await client.GetAppsAsync(cancellationToken);
        return appList.EnumerateArray()
            .Select(element => (
                element.GetProperty("key").GetString() ?? string.Empty,
                element.GetProperty("displayName").GetString() ?? string.Empty,
                element.GetProperty("source").GetString() ?? string.Empty))
            .ToList();
    }
}
