using Microsoft.AspNetCore.Mvc;

namespace Api.Features.Shortcuts.Endpoints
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
            });
        }
    }
}
