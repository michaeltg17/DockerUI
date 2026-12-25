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
                .WithDescription("""
                    Every entry is one card, addressed by its 'key'. Its 'state' is the roll-up of that card's
                    units as the runtime reported them in this reading, and nothing on this response records a
                    verb someone asked for: 'transitioning' appears only where the runtime marks the in-between
                    itself (the daemon's '(health: starting)', a pod that is Pending or being drained). A docker
                    container inside its stop grace keeps reporting 'running' with no marker of any kind, so a
                    stopping app is indistinguishable from a running one to a client that did not ask it.
                    """)
                .Produces<IReadOnlyList<AppDto>>(StatusCodes.Status200OK)
                .WithDaemonProblem();
        }
    }
}
