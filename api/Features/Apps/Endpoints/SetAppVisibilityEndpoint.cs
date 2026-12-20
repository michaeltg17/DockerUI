using Api.Exceptions;
using Api.Features.Apps.Background;
using Api.Features.Apps.Hubs;
using Api.Features.Settings;
using Api.Features.Shortcuts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace Api.Features.Apps.Endpoints
{
    internal sealed record AppVisibility(bool Hidden);

    /// <summary>
    /// PUT /api/apps/visibility?app=&lt;key&gt; — hides or shows a card. Runtime apps are
    /// keyed by their card key in 'DockerUI:Apps'; shortcut cards (manual or discovered) are
    /// records in 'DockerUI:Shortcuts', so they are hidden on their own record.
    /// </summary>
    internal static class SetAppVisibilityEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPut("/visibility", async (
                [FromQuery] string app,
                AppVisibility input,
                SettingsStore settingsStore,
                ShortcutService shortcutService,
                AppService appService,
                IHubContext<AppAppsHub> hubContext,
                IAppStateMonitor monitor,
                CancellationToken cancellationToken) =>
            {
                AppKeyValidator.Validate(app);

                // Resolve against the raw container list so hidden apps still count as existing;
                // shortcuts live in the settings file and are resolved the same way.
                if (await appService.TryResolveAppAsync(app, cancellationToken).ConfigureAwait(false))
                {
                    settingsStore.SaveAppHidden(app, input.Hidden);
                }
                else if (!shortcutService.SetHidden(app, input.Hidden))
                {
                    throw new AppNotFoundException(app);
                }

                await AppsEndpointsBroadcast.BroadcastAsync(appService, hubContext, monitor, cancellationToken).ConfigureAwait(false);
                return Results.NoContent();
            });
        }
    }
}
