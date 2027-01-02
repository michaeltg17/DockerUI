using DockerUI.Api.Exceptions;
using DockerUI.Api.Features.Apps;
using DockerUI.Api.Features.Apps.Runtime;
using DockerUI.Api.Setup;

namespace DockerUI.Api.Features.Self
{
    internal static class RestartSelfEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPost("/restart", async (
                IAppRuntime runtime,
                AppService appService,
                CancellationToken cancellationToken) =>
            {
                var self = await appService.GetSelfAppAsync(cancellationToken).ConfigureAwait(false)
                    ?? throw new NotRunningInContainerException("The dashboard is not running in a container.");
                var targets = await appService.ResolveAppUnitsAsync(self, cancellationToken).ConfigureAwait(false);
                await runtime.RestartAsync(targets, cancellationToken).ConfigureAwait(false);

                return Results.NoContent();
            })
                .WithSummary("Restart the dashboard itself")
                .WithDescription("Through the runtime, as with any other card. No card key is asked for: the " +
                    "dashboard's own card is in neither app list, so this is one of the only two verbs that " +
                    "reach it, and it resolves the key itself. This is how a settings change that needs a " +
                    "restart is applied by a client.")
                .Produces(StatusCodes.Status204NoContent)
                .WithSelfVerbProblems();
        }
    }
}
