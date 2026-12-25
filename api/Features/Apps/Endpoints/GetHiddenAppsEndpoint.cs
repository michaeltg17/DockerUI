using DockerUI.Api.Domain;
using DockerUI.Api.Setup;

namespace DockerUI.Api.Features.Apps.Endpoints
{
    internal static class GetHiddenAppsEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapGet("/hidden", async (AppService appService, CancellationToken cancellationToken) =>
                Results.Ok(await appService.GetHiddenAppsAsync(cancellationToken).ConfigureAwait(false)))
                .WithSummary("The cards hidden from the grid, which the visibility verb still addresses")
                .Produces<IReadOnlyList<AppDto>>(StatusCodes.Status200OK)
                .WithDaemonProblem();
        }
    }
}
