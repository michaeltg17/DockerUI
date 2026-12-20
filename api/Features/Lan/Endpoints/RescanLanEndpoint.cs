using Microsoft.AspNetCore.Mvc;

namespace Api.Features.Lan.Endpoints
{
    /// <summary>
    /// POST /api/lan/rescan?name=&lt;name&gt; - re-fetches the title and favicon of a single
    /// discovered service. Like the other shortcut endpoints it addresses the record in
    /// 'DockerUI:Shortcuts' by its name, which is the only identity that list has.
    /// </summary>
    internal static class RescanLanEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPost("rescan", async ([FromQuery] string name, LanService lanService, CancellationToken cancellationToken) =>
            {
                if (string.IsNullOrWhiteSpace(name))
                    throw new BadHttpRequestException("The service name is required.");

                await lanService.RescanAsync(name, cancellationToken).ConfigureAwait(false);
                return Results.Ok();
            });
        }
    }
}
