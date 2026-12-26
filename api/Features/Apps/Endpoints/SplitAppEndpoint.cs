using DockerUI.Api.Domain;
using DockerUI.Api.Exceptions;
using DockerUI.Api.Features.Apps.Background;
using DockerUI.Api.Features.Apps.Hubs;
using DockerUI.Api.Features.Settings;
using DockerUI.Api.Setup;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace DockerUI.Api.Features.Apps.Endpoints
{
    internal sealed record SplitAppInput(IReadOnlyCollection<string>? Services);

    /// <summary>
    /// POST /api/apps/split?app=&lt;stack key&gt; — splits the given services out of a compose
    /// stack into cards of their own. The split is persisted in 'DockerUI:AppSplits' (under
    /// the stack's card key, with the plain service names as its value) and broadcast to the
    /// UI. Splitting is a docker concept: kubernetes apps have no project and 409 here (the
    /// UI hides the Split action for them).
    /// </summary>
    internal static class SplitAppEndpoint
    {
        public static void Map(IEndpointRouteBuilder group)
        {
            group.MapPost("/split", async (
                [FromQuery] string app,
                SplitAppInput input,
                AppService appService,
                SettingsStore settingsStore,
                IHubContext<AppAppsHub> hubContext,
                IAppStateMonitor monitor,
                CancellationToken cancellationToken) =>
            {
                AppKeyValidator.Validate(app);

                var settings = settingsStore.Current;
                var targets = await appService.ResolveAppUnitsAsync(app, cancellationToken).ConfigureAwait(false);

                var project = await appService.GetAppProjectAsync(app, cancellationToken).ConfigureAwait(false)
                    ?? throw new ConflictException($"The app '{app}' is not a compose stack and cannot be split.");

                var services = input?.Services;

                if (services is null || services.Count == 0)
                    throw new BadHttpRequestException("The 'services' list must not be empty.");

                var remainingServices = targets
                    .Select(unit => unit.Name)
                    .ToHashSet(StringComparer.Ordinal);

                var stackKey = AppKey.DockerProject(project);
                var alreadySplit = AppCatalog.GetConfiguredSplitServices(settings, stackKey);

                foreach (var service in services.Distinct(StringComparer.Ordinal))
                {
                    if (string.IsNullOrWhiteSpace(service))
                        throw new BadHttpRequestException("Service names must not be empty.");

                    if (alreadySplit.Contains(service, StringComparer.Ordinal))
                        throw new ConflictException($"The service '{service}' is already split out of the stack '{project}'.");

                    if (!remainingServices.Contains(service, StringComparer.Ordinal))
                        throw new ServiceNotFoundException(service, project);
                }

                string[] split = [.. alreadySplit, .. services.Where(service => !alreadySplit.Contains(service, StringComparer.Ordinal))];
                settingsStore.SaveAppSplits(stackKey, split);
                await AppsEndpointsBroadcast.BroadcastAsync(appService, hubContext, monitor, cancellationToken).ConfigureAwait(false);
                return Results.NoContent();
            })
                .WithSummary("Give a stack's services cards of their own")
                .WithDescription("""
                    The body names the services to split out ({"services": ["api", "worker"]}); a body that
                    names none takes the whole stack. The parts are then addressed as
                    'Docker:<project>:<service>'. Splitting is a compose concept: a Kubernetes card has no
                    project to split, and answers 409.
                    """)
                .Produces(StatusCodes.Status204NoContent)
                .WithCardVerbProblems();
        }
    }
}
