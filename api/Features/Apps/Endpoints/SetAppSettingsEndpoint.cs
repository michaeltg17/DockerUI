using System.Text.Json.Nodes;
using Api.Exceptions;
using Api.Features.Apps.Background;
using Api.Features.Apps.Hubs;
using Api.Features.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace Api.Features.Apps.Endpoints
{
    /// <summary>
    /// PUT /api/apps/settings?app=&lt;key&gt; — the display name, icon and url overrides of a card,
    /// keyed by its card key in 'DockerUI:Apps'. Any card can be addressed this way, including a
    /// shortcut or a discovered service: these are the settings of a card, not of a runtime unit.
    /// </summary>
    internal static class SetAppSettingsEndpoint
    {
        // The members a settings body may name, as the request spells them (camelCase); the store
        // writes them to the members of its own settings record.
        const string DisplayNameMember = "displayName";
        const string IconMember = "icon";
        const string UrlMember = "url";

        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPut("/settings", async (
                [FromQuery] string app,
                [FromBody] JsonNode body,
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

                if (body is not JsonObject overrides)
                    throw new BadHttpRequestException("The settings body must be a JSON object.");

                settingsStore.SaveAppSettings(
                    app,
                    Member(overrides, DisplayNameMember),
                    Member(overrides, IconMember),
                    Member(overrides, UrlMember));

                await AppsEndpointsBroadcast.BroadcastAsync(appService, hubContext, monitor, cancellationToken).ConfigureAwait(false);
                return Results.NoContent();
            });
        }

        /// <summary>
        /// One member of the body as the store asks for it: absent when the body does not name it, a
        /// string when it carries one, null when it carries null — the three cases of JSON Merge Patch
        /// (RFC 7386), which is what lets a card be set back to a value it does not override. Anything
        /// that is not text or null is a malformed request; any other member of the body changes nothing.
        /// </summary>
        static SettingsMember? Member(JsonObject body, string wireName) =>
            body.TryGetPropertyValue(wireName, out var member)
                ? member switch
                {
                    null => new SettingsMember(null),
                    JsonValue text when text.TryGetValue<string>(out var value) => new SettingsMember(value),
                    _ => throw new BadHttpRequestException($"'{wireName}' must be text or null."),
                }
                : null;
    }
}
