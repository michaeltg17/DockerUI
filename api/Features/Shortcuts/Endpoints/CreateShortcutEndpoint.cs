using DockerUI.Api.Domain;

namespace DockerUI.Api.Features.Shortcuts.Endpoints
{
    internal static class CreateShortcutEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPost("/", async (
                ShortcutRequest input,
                ShortcutService shortcutService,
                CancellationToken cancellationToken) =>
                Results.Ok(await shortcutService.CreateAsync(
                    new Shortcut(input.Name, input.Url, input.Icon),
                    input.Color,
                    cancellationToken).ConfigureAwait(false)))
                .WithSummary("Add a link to the dashboard")
                .WithDescription("""
                    The name becomes the card key 'Shortcut:<name>', so a name that is already taken is refused
                    rather than silently replacing another card. A 'url' is accepted only when it is an absolute
                    http(s) url; a blank 'icon' means no icon, and no 'color' member means the card keeps a color
                    derived from its key.
                    """)
                .Produces<Shortcut>(StatusCodes.Status200OK)
                .ProducesProblem(StatusCodes.Status400BadRequest)
                .ProducesProblem(StatusCodes.Status409Conflict);
        }
    }
}
