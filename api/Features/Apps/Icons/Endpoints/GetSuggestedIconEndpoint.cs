using Api.Settings;

namespace Api.Features.Apps.Icons.Endpoints
{
    /// <summary>
    /// GET /api/icons/suggest?name=&lt;name&gt;&amp;image=&lt;image ref&gt; (image may repeat).
    ///
    /// The suggest input is form state, not app state: the shortcut dialog has only a name (no container,
    /// and no app exists yet), the edit dialog has the display name being typed plus the app's container
    /// images from the apps feed. It is a side-effect-free read of the icon catalog, so it is a GET on the
    /// catalog, and no <c>icons</c> segment is reserved from the user-controlled <c>/api/apps/&lt;key&gt;</c>
    /// namespace. Both parameters are access paths into the same image-keyed table
    /// (<see cref="AppIconMapping"/>), which is why the name suggestion is a fallback for the image one.
    /// </summary>
    internal static class GetSuggestedIconEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapGet("/suggest", (
                HttpContext http,
                AppSettingsStore settingsStore,
                IAppIconCatalog iconCatalog,
                ILoggerFactory loggerFactory) =>
            {
                var name = http.Request.Query["name"].ToString();
                var images = http.Request.Query["image"].ToArray();
                var logger = loggerFactory.CreateLogger(nameof(GetSuggestedIconEndpoint));

                // The same chain the app cards follow in AppCatalog.AssembleApp, minus the
                // per-app override and the docker label: the settings mappings first, then
                // the built-in catalog.
                var liveIconCatalog = settingsStore.Current?.Icons is { Count: > 0 } icons
                    ? new AppIconCatalog(icons, logger)
                    : null;

                var icon = AppCatalog.GetCatalogIcon(images, liveIconCatalog)
                    ?? NameIcon(liveIconCatalog, name)
                    ?? NameIcon(iconCatalog, name)
                    ?? AppCatalog.GetCatalogIcon(images, iconCatalog);

                return Results.Ok(new { icon });
            });
        }

        /// <summary>Matches a name against the icon catalog (exact match, then fuzzy).</summary>
        static string? NameIcon(IAppIconCatalog? iconCatalog, string name) =>
            iconCatalog is not null && iconCatalog.TryGetIconForName(name, out var icon)
                ? icon
                : null;
    }
}
