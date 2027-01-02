using System.Text.Json.Nodes;
using DockerUI.Api.Domain;
using DockerUI.Api.Exceptions;
using DockerUI.Api.Features.Apps.Background;
using DockerUI.Api.Features.Apps.Hubs;
using DockerUI.Api.Features.Settings;
using DockerUI.Api.Settings;
using DockerUI.Api.Setup;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace DockerUI.Api.Features.Apps.Endpoints
{
    /// <summary>
    /// PUT /api/apps/settings?app=&lt;key&gt; — the display name, icon, url and color overrides of a card,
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
        const string ColorMember = "color";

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
                    TextMember(overrides, DisplayNameMember),
                    TextMember(overrides, IconMember),
                    UrlSetting(overrides),
                    HueMember(overrides));

                await AppsEndpointsBroadcast.BroadcastAsync(appService, hubContext, monitor, cancellationToken).ConfigureAwait(false);
                return Results.NoContent();
            })
                .WithSummary("Change what one card is called, shown, linked to, or colored")
                .WithDescription("""
                    The body is a JSON merge patch (RFC 7386): a member the request leaves out is untouched, a
                    value writes one, and 'null' removes one - which is how a field goes back to what the runtime
                    resolves. The members are 'displayName', 'icon', 'url' and 'color' (a hue, 0-359).

                    A card's 'icon' has three states, and they are three different requests: a path, an empty
                    string (the operator's own 'no icon', which suppresses the inference below it), and no member
                    at all (no decision). The same three states are what GET /api/apps reports back, as
                    'iconOverride' and 'icon'. A 'url' is accepted only when it is an absolute http(s) url; a
                    relative or scheme-less value is refused rather than stored as a link that opens nothing.
                    """)
                .Produces(StatusCodes.Status204NoContent)
                .WithCardVerbProblems();
        }

        /// <summary>
        /// One text member of the body as the store asks for it: absent when the body does not name it, a
        /// string when it carries one, null when it carries null — the three cases of JSON Merge Patch
        /// (RFC 7386), which is what lets a card be set back to a value it does not override. Anything
        /// that is not text or null is a malformed request; any other member of the body changes nothing.
        /// </summary>
        static SettingsMember<string?>? TextMember(JsonObject body, string wireName) =>
            body.TryGetPropertyValue(wireName, out var member)
                ? member switch
                {
                    null => new SettingsMember<string?>(null),
                    JsonValue text when text.TryGetValue<string>(out var value) => new SettingsMember<string?>(value),
                    _ => throw new BadHttpRequestException($"'{wireName}' must be text or null."),
                }
                : null;

        /// <summary>
        /// The url member, in the same three cases as the text members, with one difference that belongs to
        /// this setting: a blank url is not a bad url, it is the card's operator saying 'no url override',
        /// which is what the store writes for it. Anything else has to be an address something can be sent
        /// to - the same rule a shortcut's url is held to, so a card and a shortcut that open one address
        /// cannot disagree about whether it is one. The UI prefixes what a person types into the card's
        /// dialog, so this guards the client that is not the UI: a script, an agent, a hand-written request.
        /// </summary>
        static SettingsMember<string?>? UrlSetting(JsonObject body)
        {
            var member = TextMember(body, UrlMember);

            return member is { Value: var value } && !string.IsNullOrWhiteSpace(value)
                ? new SettingsMember<string?>(AbsoluteUrl.Validate(value, UrlSubject))
                : member;
        }

        /// <summary>
        /// The subject the shared url rule names in its refusal, in this verb's own vocabulary: the parameter
        /// a caller addresses a card with is <c>app</c> and its 404 says "The app '&lt;key&gt;' was not found",
        /// so a rejected body from this verb reads like the rest of its answers.
        /// </summary>
        const string UrlSubject = "app";

        /// <summary>
        /// The color member, in the same three cases as the text members. A hue is a whole number of
        /// degrees, and the bound is the one the setting itself defines: a hand-written settings file is
        /// refused at boot for the same range this verb refuses in a request, so neither lets a card be
        /// given a color nothing can render.
        /// </summary>
        static SettingsMember<int?>? HueMember(JsonObject body) =>
            body.TryGetPropertyValue(ColorMember, out var member)
                ? member switch
                {
                    null => new SettingsMember<int?>(null),
                    JsonValue number when number.TryGetValue(out int hue)
                        && hue is >= 0 and <= AppUserSettings.MaxIconHue => new SettingsMember<int?>(hue),
                    _ => throw new BadHttpRequestException(
                        $"'{ColorMember}' must be a whole hue between 0 and {AppUserSettings.MaxIconHue} degrees, or null."),
                }
                : null;
    }
}
