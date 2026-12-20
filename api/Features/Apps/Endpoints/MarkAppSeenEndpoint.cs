using Api.Exceptions;
using Api.Features.Apps.Background;
using Api.Features.Apps.Hubs;
using Api.Features.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace Api.Features.Apps.Endpoints
{
    /// <summary>
    /// POST /api/apps/seen?app=&lt;key&gt; — the first interaction with a 'new' card clears the
    /// tag: the per-app 'New' flag is dropped and every client gets the fresh list.
    /// </summary>
    internal static class MarkAppSeenEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPost("/seen", async (
                [FromQuery] string app,
                SettingsStore settingsStore,
                AppService appService,
                IHubContext<AppAppsHub> hubContext,
                IAppStateMonitor monitor,
                CancellationToken cancellationToken) =>
            {
                AppKeyValidator.Validate(app);

                // Resolve against the raw container list so hidden apps still count as existing.
                if (!await appService.TryResolveAppAsync(app, cancellationToken).ConfigureAwait(false))
                    throw new AppNotFoundException(app);

                settingsStore.SaveAppSeen(app);
                await AppsEndpointsBroadcast.BroadcastAsync(appService, hubContext, monitor, cancellationToken).ConfigureAwait(false);
                return Results.NoContent();
            });
        }
    }
}
