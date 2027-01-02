using Microsoft.AspNetCore.Mvc;

namespace DockerUI.Api.Features.Shortcuts.Endpoints
{
    /// <summary>DELETE /api/shortcuts?name=&lt;name&gt;</summary>
    internal static class DeleteShortcutEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapDelete("/", async (
                [FromQuery] string name,
                ShortcutService shortcutService,
                CancellationToken cancellationToken) =>
            {
                await shortcutService.DeleteAsync(name, cancellationToken).ConfigureAwait(false);
                return Results.NoContent();
            })
                .WithSummary("Remove a link")
                .WithDescription("Only the shortcut record goes. A card's other settings are keyed by 'Shortcut:<name>', " +
                    "so they stay in the settings file in case the same link is added again.")
                .Produces(StatusCodes.Status204NoContent)
                .ProducesProblem(StatusCodes.Status404NotFound);
        }
    }
}
