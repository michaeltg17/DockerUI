using Api.Exceptions;
using Api.Features.Apps;
using Api.Features.Apps.Runtime;
using Api.Setup;

namespace Api.Features.Self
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
                .WithDescription("A stopped card stays in the list, so the dashboard can be started again the " +
                    "ordinary way - including from the runtime's own tools.")
                .Produces(StatusCodes.Status204NoContent)
                .WithSelfVerbProblems();
        }
    }
}
