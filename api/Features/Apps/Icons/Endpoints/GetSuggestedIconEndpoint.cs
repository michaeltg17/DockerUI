using DockerUI.Api.Settings;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace DockerUI.Api.Features.Apps.Icons.Endpoints
{
    /// <summary>
    /// GET /api/icons/suggest?cardName=&lt;name&gt;&amp;containerImage=&lt;image ref&gt; (containerImage may repeat).
    ///
    /// The suggest input is form state, not app state: the shortcut dialog has only a name (no container,
    /// and no app exists yet), the edit dialog has the display name being typed plus the app's container
    /// images from the apps feed. The query names say which of the two a caller is sending: a card's display
    /// name, or an image reference a runtime publishes - a bare <c>image</c> on an icons endpoint reads as the
    /// icon's own picture. It is a side-effect-free read of the icon catalog, so it is a GET on the
    /// catalog, and no <c>icons</c> segment is reserved from the user-controlled <c>/api/apps/&lt;key&gt;</c>
    /// namespace. Both parameters are access paths into the same image-keyed table
    /// (<see cref="AppIconMapping"/>): a deployment's mappings are keyed by image reference, and their app ids are
    /// what a card name is matched against. The order they are consulted in is the order a card's icon is
    /// resolved in (<see cref="AppCatalog.AssembleApp"/>), so a suggestion offers what the card would show.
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
                var cardName = http.Request.Query[CardNameParameter].ToString();
                var containerImages = http.Request.Query[ContainerImageParameter].ToArray();
                var logger = loggerFactory.CreateLogger(nameof(GetSuggestedIconEndpoint));

                // The same chain the app cards follow in AppCatalog.AssembleApp, minus the
                // per-app override and the docker label: the settings mappings first, then
                // the built-in catalog.
                var liveIconCatalog = settingsStore.Current?.Icons is { Count: > 0 } icons
                    ? new AppIconCatalog(icons, logger)
                    : null;

                var icon = AppCatalog.GetCatalogIcon(containerImages, liveIconCatalog)
                    ?? TryCatalogIconByName(liveIconCatalog, cardName)
                    ?? TryCatalogIconByName(iconCatalog, cardName)
                    ?? AppCatalog.GetCatalogIcon(containerImages, iconCatalog);

                return Results.Ok(new { icon });
            })
                .WithSummary("The icon this dashboard would choose for a card name or a container image")
                .WithDescription("""
                    A read of the icon catalog, not of a card: the shortcut dialog has only a name typed into it,
                    and no card exists yet. The two query values say what the caller is holding - 'cardName' is the
                    title a card would carry, 'containerImage' is an image reference a runtime publishes and may
                    repeat. The answer is the first match of the same chain a card follows: this deployment's own
                    mappings first (by image, then by name), then the built-in catalog (by name, then by image).
                    Nothing is written: a suggestion only prefills a form, and what a card shows is its own 'icon'
                    setting. The answer is an object with one member, 'icon': the path to serve, or null when
                    nothing matched.
                    """)
                .AddOpenApiOperationTransformer(DescribeQuery);
        }

        /// <summary>
        /// The query names this endpoint reads, as one place to spell them. They name what the caller is holding:
        /// a card's display name, and an image reference a runtime publishes. A bare <c>image</c> on an icons
        /// endpoint reads as the icon's own picture, which is the one confusion this api has to answer for.
        /// </summary>
        const string CardNameParameter = "cardName";
        const string ContainerImageParameter = "containerImage";

        /// <summary>
        /// The two query values this endpoint reads out of the request itself, so the generated document has no
        /// parameter to describe. Named here rather than left for a caller to guess from the prose: the container
        /// image references repeat, and a caller that sends one of them once gets a different answer.
        /// </summary>
        static Task DescribeQuery(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
        {
            var parameters = operation.Parameters ??= [];
            parameters.Add(QueryParameter(CardNameParameter,
                "What a person is typing: the title a card would carry - a stack name, a service name or a " +
                "shortcut title. It is matched against the catalog's app ids (exact, then a similar one)."));
            parameters.Add(QueryParameter(ContainerImageParameter,
                "A container image reference, for example 'nginx:1.27'. May repeat, and each one is tried as " +
                "written and by its last path segment. This deployment's own mappings are matched by the image " +
                "before any name is matched at all.", repeated: true));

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

        /// <summary>
        /// Asks one catalog for the icon of a card's display name. The catalog's keys are app ids ('radarr',
        /// 'postgres'), so this is a card name matched against them: exact first, then a similar one.
        /// </summary>
        static string? TryCatalogIconByName(IAppIconCatalog? iconCatalog, string cardName) =>
            iconCatalog is not null && iconCatalog.TryGetIconForName(cardName, out var icon)
                ? icon
                : null;
    }
}
