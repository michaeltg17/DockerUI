using Api.Exceptions;
using Api.Features.Apps.Background;
using Api.Features.Apps.Hubs;
using Api.Features.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace Api.Features.Apps.Endpoints
{
    internal sealed record AppSettingsInput(string? DisplayName, string? Icon, string? Url);

    /// <summary>
    /// PUT /api/apps/settings?app=&lt;key&gt; — the display name, icon and url overrides of a card,
    /// keyed by its card key in 'DockerUI:Apps'. Any card can be addressed this way, including a
    /// shortcut or a discovered service: these are the settings of a card, not of a runtime unit.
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

                // The card must exist before its settings change; its runtime units need not.
                if (!await appService.TryResolveCardAsync(app, cancellationToken).ConfigureAwait(false))
                    throw new AppNotFoundException(app);

                settingsStore.SaveAppSettings(app, input.DisplayName, input.Icon, input.Url);
                await AppsEndpointsBroadcast.BroadcastAsync(appService, hubContext, monitor, cancellationToken).ConfigureAwait(false);
                return Results.NoContent();
            });
        }
    }
}
