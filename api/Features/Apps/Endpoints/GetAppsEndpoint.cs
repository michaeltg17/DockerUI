using DockerUI.Api.Domain;
using DockerUI.Api.Setup;

namespace DockerUI.Api.Features.Apps.Endpoints
{
    internal static class GetAppsEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapGet("/", async (AppService appService, CancellationToken cancellationToken) =>
                Results.Ok(await appService.GetAppsAsync(cancellationToken).ConfigureAwait(false)))
                .WithSummary("Every card the dashboard shows, as one list")
                .Produces<IReadOnlyList<AppDto>>(StatusCodes.Status200OK)
                .WithDaemonProblem();
        }
    }
}
