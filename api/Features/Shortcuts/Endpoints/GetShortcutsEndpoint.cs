using DockerUI.Api.Domain;

namespace DockerUI.Api.Features.Shortcuts.Endpoints
{
    internal static class GetShortcutsEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapGet("/", (ShortcutService shortcutService) => Results.Ok(shortcutService.GetAll()))
                .WithSummary("The links a person added by hand")
                .WithDescription("Only hand-added shortcuts are here. What a LAN scan observed is a different " +
                    "kind of card and comes from the apps list, not from this list.")
                .Produces<IReadOnlyList<Shortcut>>(StatusCodes.Status200OK);
        }
    }
}
