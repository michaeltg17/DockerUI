using DockerUI.Api.Features.Apps.Endpoints;
using DockerUI.Api.Features.Apps.Hubs;
using DockerUI.Api.Features.Apps.Icons.Endpoints;
using DockerUI.Api.Features.Auth.Endpoints;
using DockerUI.Api.Features.Health;
using DockerUI.Api.Features.Lan.Endpoints;
using DockerUI.Api.Features.Logging;
using DockerUI.Api.Features.Self;
using DockerUI.Api.Features.Settings;
using DockerUI.Api.Features.Shortcuts.Endpoints;

namespace DockerUI.Api.Setup;

internal static class EndpointsMapper
{
    public const string BasePath = "api";

    /// <summary>The base path with a leading slash, for prefix checks (PathString requires the leading '/').</summary>
    public const string BasePathPrefix = $"/{BasePath}";

    public const string AppsPath = $"{BasePath}/apps";
    public const string AppsHubPath = $"{AppsPath}/hub";
    public const string AuthPath = $"{BasePath}/auth";
    public const string IconsPath = $"{BasePath}/icons";
    public const string ShortcutsPath = $"{BasePath}/shortcuts";
    public const string SelfPath = $"{BasePath}/self";
    public const string LanPath = $"{BasePath}/lan";

    public static WebApplication MapEndpoints(this WebApplication app)
    {
        HealthEndpoints.Map(app);
        GetSettingsEndpoint.Map(app);
        GetLogsEndpoint.Map(app);

        var apps = app.MapGroup(AppsPath);
        GetAppsEndpoint.Map(apps);
        GetHiddenAppsEndpoint.Map(apps);
        StartAppEndpoint.Map(apps);
        StopAppEndpoint.Map(apps);
        RestartAppEndpoint.Map(apps);
        GetAppLogsEndpoint.Map(apps);
        SetAppOrderEndpoint.Map(apps);
        SetAppVisibilityEndpoint.Map(apps);
        SetAppSettingsEndpoint.Map(apps);
        MarkAppSeenEndpoint.Map(apps);
        SplitAppEndpoint.Map(apps);
        JoinAppEndpoint.Map(apps);

        var icons = app.MapGroup(IconsPath);
        GetIconsEndpoint.Map(icons);
        GetSuggestedIconEndpoint.Map(icons);

        var shortcuts = app.MapGroup(ShortcutsPath);
        GetShortcutsEndpoint.Map(shortcuts);
        CreateShortcutEndpoint.Map(shortcuts);
        UpdateShortcutEndpoint.Map(shortcuts);
        DeleteShortcutEndpoint.Map(shortcuts);

        var auth = app.MapGroup(AuthPath);
        GetMeEndpoint.Map(auth);
        LoginEndpoint.Map(auth);

        var lan = app.MapGroup(LanPath);
        LanScanEndpoint.Map(lan);
        RescanLanEndpoint.Map(lan);

        // The only verbs that act on the dashboard itself: no app list names that card, so the card verbs
        // cannot answer for it, and these two resolve its own key rather than being given one.
        var self = app.MapGroup(SelfPath);
        RestartSelfEndpoint.Map(self);
        StopSelfEndpoint.Map(self);

        //The document this app describes itself with, served under the API prefix like every route it
        //describes: that is what puts it behind the same session rule and answers a wrong path as a problem.
        app.MapOpenApi(OpenApiConfigurator.DocumentPath);

        app.MapHub<AppAppsHub>(AppsHubPath);

        return app;
    }
}
