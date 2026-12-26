using DockerUI.Api.Exceptions;
using DockerUI.Api.Features.Apps.Background;
using DockerUI.Api.Features.Apps.Hubs;
using DockerUI.Api.Settings;
using DockerUI.Api.Setup;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace DockerUI.Api.Features.Apps.Endpoints
{
    /// <summary>
    /// POST /api/apps/seen?app=&lt;key&gt; — the first interaction with a 'new' card clears the
    /// tag: the card's 'new' flag is dropped from the dashboard's state file and every client
    /// gets the fresh list.
    /// </summary>
    internal static class MarkAppSeenEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPost("/seen", async (
                [FromQuery] string app,
                AppStateStore appStateStore,
                AppService appService,
                IHubContext<AppAppsHub> hubContext,
                IAppStateMonitor monitor,
                CancellationToken cancellationToken) =>
            {
                AppKeyValidator.Validate(app);

                // Any card can carry the tag - a container, a shortcut, a discovered service - so the
                // card is resolved the way the settings endpoints resolve it, not as a runtime app.
                if (!await appService.TryResolveCardAsync(app, cancellationToken).ConfigureAwait(false))
                    throw new AppNotFoundException(app);

                appStateStore.MarkAppSeen(app);
                await AppsEndpointsBroadcast.BroadcastAsync(appService, hubContext, monitor, cancellationToken).ConfigureAwait(false);
                return Results.NoContent();
            })
                .WithSummary("Clear a card's 'new' badge - the first interaction with it")
                .Produces(StatusCodes.Status204NoContent)
                .WithCardVerbProblems();
        }
    }
}
