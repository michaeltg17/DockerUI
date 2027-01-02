using DockerUI.Api.Settings;

namespace DockerUI.Api.Features.Apps.Icons.Endpoints
{
    /// <summary>GET /api/icons - every icon path the dashboard can serve, for the icon picker.</summary>
    internal static class GetIconsEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapGet("/", (AppSettingsStore settingsStore) =>
            {
                var builtIn = IconMappingLoader.LoadBuiltIn();
                var custom = settingsStore.Current?.Icons;

                var icons = builtIn
                    .Concat(custom is null ? [] : custom)
                    .Where(mapping => !string.IsNullOrWhiteSpace(mapping.Icon))
                    .Select(mapping => $"/icons/{mapping.Icon}")
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(icon => icon, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                return Results.Ok(icons);
            })
                .WithSummary("Every icon path this dashboard can serve")
                .WithDescription("The built-in catalog and this deployment's own mappings, as the urls a card's " +
                    "'icon' setting may hold.")
                .Produces<IReadOnlyList<string>>(StatusCodes.Status200OK);
        }
    }
}
