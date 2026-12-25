using DockerUI.Api.Features.Apps.Endpoints;
using DockerUI.Api.Setup;
using Microsoft.AspNetCore.Mvc;

namespace DockerUI.Api.Features.Lan.Endpoints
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
            })
                .WithSummary("Ask one discovered card what it publishes now")
                .WithDescription("Re-reads the page title and icon of one endpoint and records the new answer in " +
                    "the state file. Only a card that came from a scan has such a record, so any other card key " +
                    "is answered as a card this verb does not own.")
                .Produces(StatusCodes.Status200OK)
                .WithCardVerbProblems();
        }
    }
}
