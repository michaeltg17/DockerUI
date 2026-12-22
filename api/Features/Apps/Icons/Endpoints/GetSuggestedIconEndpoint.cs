using Api.Settings;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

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
                var name = http.Request.Query[NameParameter].ToString();
                var images = http.Request.Query[ImageParameter].ToArray();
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
            })
                .WithSummary("The icon this dashboard would choose for a name or an image reference")
                .WithDescription("""
                    A read of the icon catalog, not of a card: the shortcut dialog has only a name typed into it,
                    and no card exists yet. The answer is the first match of the same chain a card follows - this
                    deployment's own mappings first, then the built-in catalog, by image reference and then by name
                    (exact match, then a similar one). Nothing is written: a suggestion only prefills a form, and
                    what a card shows is its own 'icon' setting. The answer is an object with one member, 'icon':
                    the path to serve, or null when nothing matched.
                    """)
                .AddOpenApiOperationTransformer(DescribeQuery);
        }

        /// <summary>The query names this endpoint reads, as one place to spell them.</summary>
        const string NameParameter = "name";
        const string ImageParameter = "image";

        /// <summary>
        /// The two query values this endpoint reads out of the request itself, so the generated document has no
        /// parameter to describe. Named here rather than left for a caller to guess from the prose: 'image'
        /// repeating is part of the call, and a caller that sends it once gets a different answer.
        /// </summary>
        static Task DescribeQuery(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
        {
            var parameters = operation.Parameters ??= [];
            parameters.Add(QueryParameter(NameParameter,
                "What a person is typing: a stack name, a service name or a shortcut title."));
            parameters.Add(QueryParameter(ImageParameter,
                "An image reference, for example 'nginx:1.27'. May repeat; the image references are tried " +
                "before the name.", repeated: true));

            return Task.CompletedTask;
        }

        /// <summary>A query parameter of this endpoint, described the way the request is actually made.</summary>
        static OpenApiParameter QueryParameter(string name, string description, bool repeated = false) => new()
        {
            Name = name,
            In = ParameterLocation.Query,
            Description = description,
            Explode = true,
            Schema = repeated
                ? new OpenApiSchema { Type = JsonSchemaType.Array, Items = new OpenApiSchema { Type = JsonSchemaType.String } }
                : new OpenApiSchema { Type = JsonSchemaType.String },
        };

        /// <summary>Matches a name against the icon catalog (exact match, then fuzzy).</summary>
        static string? NameIcon(IAppIconCatalog? iconCatalog, string name) =>
            iconCatalog is not null && iconCatalog.TryGetIconForName(name, out var icon)
                ? icon
                : null;
    }
}
