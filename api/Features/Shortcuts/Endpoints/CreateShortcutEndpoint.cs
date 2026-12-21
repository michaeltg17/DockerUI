using Api.Domain;

namespace Api.Features.Shortcuts.Endpoints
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
                    cancellationToken).ConfigureAwait(false)));
        }
    }
}
