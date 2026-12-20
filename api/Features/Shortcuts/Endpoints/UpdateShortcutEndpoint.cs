using Api.Domain;
using Microsoft.AspNetCore.Mvc;

namespace Api.Features.Shortcuts.Endpoints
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
                Results.Ok(await shortcutService.UpdateAsync(name, input, cancellationToken).ConfigureAwait(false)));
        }
    }
}
