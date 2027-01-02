using DockerUI.Api.Domain;
using Microsoft.AspNetCore.Mvc;

namespace DockerUI.Api.Features.Shortcuts.Endpoints
{
    /// <summary>
    /// PUT /api/shortcuts?name=&lt;name&gt; — updates a shortcut record. The shortcut is
    /// addressed by the name it carries in 'DockerUI:Shortcuts' (its identity inside that
    /// list), not by a card key: a card's key is derived from the record, so renaming the
    /// record is what changes the card.
    /// </summary>
    internal static class UpdateShortcutEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPut("/", async (
                [FromQuery] string name,
                Shortcut input,
                ShortcutService shortcutService,
                CancellationToken cancellationToken) =>
                Results.Ok(await shortcutService.UpdateAsync(name, input, cancellationToken).ConfigureAwait(false)))
                .WithSummary("Rename a link, or change where it points")
                .WithDescription("The shortcut is addressed by the name it carries in the shortcuts list, not by a " +
                    "card key: a shortcut card's key is derived from that name, so renaming it moves the card and " +
                    "everything set on it - its hidden state, its color - to the new key.")
                .Produces<Shortcut>(StatusCodes.Status200OK)
                .ProducesProblem(StatusCodes.Status400BadRequest)
                .ProducesProblem(StatusCodes.Status404NotFound)
                .ProducesProblem(StatusCodes.Status409Conflict);
        }
    }
}
