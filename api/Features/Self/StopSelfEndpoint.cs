using DockerUI.Api.Exceptions;
using DockerUI.Api.Features.Apps;
using DockerUI.Api.Features.Apps.Runtime;
using DockerUI.Api.Setup;

namespace DockerUI.Api.Features.Self
{
    internal static class StopSelfEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPost("/stop", async (
                IAppRuntime runtime,
                AppService appService,
                CancellationToken cancellationToken) =>
            {
                var self = await appService.GetSelfAppAsync(cancellationToken).ConfigureAwait(false)
                    ?? throw new NotRunningInContainerException("The dashboard is not running in a container.");
                var targets = await appService.ResolveAppUnitsAsync(self, cancellationToken).ConfigureAwait(false);
                await runtime.StopAsync(targets, cancellationToken).ConfigureAwait(false);

                return Results.NoContent();
            })
                .WithSummary("Stop the dashboard itself")
                .WithDescription("The container answers nothing afterwards, so bringing it back is the " +
                    "deployment's doing - there is deliberately no matching start, because a stopped dashboard " +
                    "has no api left to ask.")
                .Produces(StatusCodes.Status204NoContent)
                .WithSelfVerbProblems();
        }
    }
}
