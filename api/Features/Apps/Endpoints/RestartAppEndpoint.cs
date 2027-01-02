using DockerUI.Api.Domain;
using DockerUI.Api.Features.Apps.Background;
using DockerUI.Api.Features.Apps.Hubs;
using DockerUI.Api.Features.Apps.Runtime;
using DockerUI.Api.Setup;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace DockerUI.Api.Features.Apps.Endpoints
{
    /// <summary>POST /api/apps/restart?app=&lt;key&gt;</summary>
    internal static class RestartAppEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPost("/restart", async (
                [FromQuery] string app,
                IAppRuntime runtime,
                AppService appService,
                IHubContext<AppAppsHub> hubContext,
                IAppStateMonitor monitor,
                CancellationToken cancellationToken) =>
            {
                AppKeyValidator.Validate(app);
                var targets = await appService.ResolveAppUnitsAsync(app, cancellationToken).ConfigureAwait(false);
                await runtime.RestartAsync(targets, cancellationToken).ConfigureAwait(false);

                var restarted = await appService.GetAppAsync(app, cancellationToken).ConfigureAwait(false);
                await AppsEndpointsBroadcast.BroadcastAsync(appService, hubContext, monitor, cancellationToken).ConfigureAwait(false);
                return Results.Ok(restarted);
            })
                .WithSummary("Restart what a card addresses")
                .Produces<AppDto>(StatusCodes.Status200OK)
                .WithCardVerbProblems();
        }
    }
}
