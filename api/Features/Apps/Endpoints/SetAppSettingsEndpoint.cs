using Api.Features.Apps.Background;
using Api.Features.Apps.Hubs;
using Api.Features.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace Api.Features.Apps.Endpoints
{
    internal sealed record AppSettingsInput(string? DisplayName, string? Icon, string? Url);

    /// <summary>
    /// PUT /api/apps/settings?app=&lt;key&gt; — the display name, icon and url overrides of a
    /// runtime card, keyed by its card key in 'DockerUI:Apps'. Shortcut cards carry these on
    /// their own record (/api/shortcuts), so they are not addressed here.
    /// </summary>
    internal static class SetAppSettingsEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPut("/settings", async (
                [FromQuery] string app,
                AppSettingsInput input,
                SettingsStore settingsStore,
                AppService appService,
                IHubContext<AppAppsHub> hubContext,
                IAppStateMonitor monitor,
                CancellationToken cancellationToken) =>
            {
                AppKeyValidator.Validate(app);

                // Resolve against the live runtime so the app must exist before its settings change.
                await appService.ResolveAppUnitsAsync(app, cancellationToken).ConfigureAwait(false);

                settingsStore.SaveAppSettings(app, input.DisplayName, input.Icon, input.Url);
                await AppsEndpointsBroadcast.BroadcastAsync(appService, hubContext, monitor, cancellationToken).ConfigureAwait(false);
                return Results.NoContent();
            });
        }
    }
}
