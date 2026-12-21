using Api.Features.Apps.Endpoints;
using Microsoft.AspNetCore.Mvc;

namespace Api.Features.Lan.Endpoints
{
    /// <summary>
    /// POST /api/lan/rescan?app=&lt;key&gt; - re-fetches the title and favicon of one discovered
    /// service and records the new answer in the state file. Addressed by card key like every
    /// other card operation: a discovered card is keyed by the endpoint it opens
    /// (<c>Lan:&lt;host&gt;:&lt;port&gt;</c>), which is also what its record in the state file is keyed by.
    /// </summary>
    internal static class RescanLanEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPost("rescan", async ([FromQuery] string app, LanService lanService, CancellationToken cancellationToken) =>
            {
                AppKeyValidator.Validate(app);
                await lanService.RescanCardAsync(app, cancellationToken).ConfigureAwait(false);
                return Results.Ok();
            });
        }
    }
}
