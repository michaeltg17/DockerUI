using DockerUI.Api.Exceptions;
using DockerUI.Api.Features.Apps.Background;
using DockerUI.Api.Features.Apps.Hubs;
using DockerUI.Api.Features.Settings;
using DockerUI.Api.Setup;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace DockerUI.Api.Features.Apps.Endpoints
{
    internal sealed record AppVisibility(bool Hidden);

    /// <summary>
    /// PUT /api/apps/visibility?app=&lt;key&gt; — hides or shows a card, whatever made it one: a
    /// runtime app, a shortcut, a discovered service. The choice is the same kind of choice in every
    /// case, so it is stored the same way: 'DockerUI:Apps.&lt;key&gt;.Hidden'.
    /// </summary>
    internal static class SetAppVisibilityEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPut("/visibility", async (
                [FromQuery] string app,
                AppVisibility input,
                SettingsStore settingsStore,
                AppService appService,
                IHubContext<AppAppsHub> hubContext,
                IAppStateMonitor monitor,
                CancellationToken cancellationToken) =>
            {
                AppKeyValidator.Validate(app);

                // Resolved through the card path, not the runtime one: a hidden card still exists, and
                // the cards that are not runtime apps have no units to resolve.
                if (!await appService.TryResolveCardAsync(app, cancellationToken).ConfigureAwait(false))
                    throw new AppNotFoundException(app);

                settingsStore.SaveAppHidden(app, input.Hidden);
                await AppsEndpointsBroadcast.BroadcastAsync(appService, hubContext, monitor, cancellationToken).ConfigureAwait(false);
                return Results.NoContent();
            })
                .WithSummary("Hide a card, or show it again")
                .WithDescription("The same verb for every kind of card - a container, a shortcut, a discovered " +
                    "service - because hiding one is the same choice whichever made it.")
                .Produces(StatusCodes.Status204NoContent)
                .WithCardVerbProblems();
        }
    }
}
