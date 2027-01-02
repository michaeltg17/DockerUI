using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DockerUI.Api.Domain;
using DockerUI.Api.Features.Apps.Icons;
using DockerUI.Api.Features.Apps.Models;
using DockerUI.Api.Settings;

namespace DockerUI.Api.Features.Apps
{
    /// <summary>
    /// Pure grouping logic that turns a flat list of container snapshots into apps.
    /// Compose projects are detected via the 'com.docker.compose.project' label;
    /// containers without it become standalone apps. Every card it builds carries a
    /// qualified <see cref="AppKey"/>; the names it is built from are presentation only.
    /// </summary>
    internal static partial class AppCatalog
    {
        public const string ComposeProjectLabel = "com.docker.compose.project";
        public const string ComposeServiceLabel = "com.docker.compose.service";
        public const string IconLabel = "dockerui.icon";

        /// <summary>
        /// The key of the card a service split out of the given project gets
        /// ('Docker:web-stack:nginx'): the identity used by the API, the settings and the order.
        /// It is colon-delimited rather than joined with a '-' the way the old flat
        /// 'web-stack-nginx' was: that join made 'web' + 'stack-nginx' and 'web-stack' + 'nginx'
        /// the same card, which is the collision the qualified key exists to remove.
        /// </summary>
        public static string PartKey(string project, string service) => AppKey.DockerPart(project, service);

        /// <summary>The number of possible icon hues: a hue is an integer in [0, IconHueCount).</summary>
        const int IconHueCount = 360;

        // Prefix of the hashed hue input, so this encoding can never collide with another use
        // of a hash, and a future change of the input shape gets a new prefix instead.
        const string IconHueDomainPrefix = "docker-ui.icon-hue.v1\0";

        /// <summary>
        /// The icon hue of a card: a pure function of (source, card key), so the same card
        /// always gets the same hue and nothing has to be persisted to keep it stable — a stack
        /// that is removed and recreated comes back in its own color, and no hue is ever written
        /// to the settings file. A user-set 'DockerUI:Apps.&lt;key&gt;.Color' overrides it. The
        /// hue is decoration, so changing this function only re-colors the default cards.
        /// </summary>
        public static int IconHue(AppSource source, string key)
        {
            // The source token is the one the API puts on the wire (JsonStringEnumConverter
            // with the camelCase policy), so the hue can be re-derived from what a client sees.
            var digest = SHA256.HashData(
                Encoding.UTF8.GetBytes($"{IconHueDomainPrefix}{JsonNamingPolicy.CamelCase.ConvertName(source.ToString())}\0{key}"));

            // Big-endian on purpose: the result must not depend on the host's byte order.
            // The modulo bias of a 32-bit value over 360 hues is below 1e-7, which is noise
            // for a color.
            return (int)(BinaryPrimitives.ReadUInt32BigEndian(digest) % IconHueCount);
        }

        // Docker daemon container states (the 'State' values of the list response).
        public const string StateCreated = "created";
        public const string StateRunning = "running";
        public const string StateRestarting = "restarting";
        public const string StateExited = "exited";
        public const string StateDead = "dead";

        /// <summary>The exit code of a process killed by the OOM killer (SIGKILL = 128 + 9).</summary>
        const int OomKilledExitCode = 137;

        // The daemon's status line carries the exit code of exited and restarting
        // containers: 'Exited (7) 5 seconds ago', 'Restarting (5) 2 seconds ago'.
        [GeneratedRegex(@"^(?:Exited|Restarting) \((\d+)\)", RegexOptions.CultureInvariant)]
        private static partial Regex CreateStatusExitCodeRegex();

        const string UnhealthySuffix = "(unhealthy)";

        // The other half of the daemon's health verdict: while a health-checked container is inside
        // its start period (or before its first check has run), its status line says
        // 'Up 12 seconds (health: starting)'. Measured on Docker 29.10: a failing check during the
        // start period does not count towards 'unhealthy', so that status is what the whole period
        // reads - the daemon's own word for 'this unit is not ready yet'.
        const string HealthStartingMarker = "(health: starting)";

        internal static readonly ushort[] PreferredWebPorts =
        [
            80, 8080, 3000, 8000, 5000, 8888, 9000, 9090, 5173, 4200, 443, 8443,
        ];

        public static (IReadOnlyList<AppDto> Visible, IReadOnlyList<AppDto> Hidden) BuildApps(
            ILogger logger,
            IEnumerable<ContainerSnapshot> containers,
            IAppIconCatalog? iconCatalog = null,
            Uri? baseUrl = null,
            DockerUISettings? settings = null,
            string? selfKey = null)
        {
            var apps = new List<AppDto>();

            var groups = containers
                .GroupBy(GetProject)
                .ToList();

            foreach (var group in groups
                .Where(group => group.Key is not null)
                .OrderBy(group => group.Key, StringComparer.Ordinal))
            {
                var projectName = group.Key!;
                var stackKey = AppKey.DockerProject(projectName);
                var splitServices = GetSplitServices(group, stackKey, settings);
                var splitSet = splitServices.ToHashSet(StringComparer.Ordinal);

                // One card per split-out service (all its replicas grouped under it); the
                // stack card covers only the remaining containers. The part's card shows the
                // service name, while its key keeps the project it came from.
                foreach (var service in splitServices)
                {
                    var part = group
                        .Where(container => string.Equals(GetServiceName(container), service, StringComparison.Ordinal))
                        .ToList();

                    apps.Add(BuildApp(
                        PartKey(projectName, service),
                        service,
                        part,
                        iconCatalog,
                        baseUrl,
                        settings,
                        logger,
                        splitFrom: stackKey));
                }

                var remaining = group
                    .Where(container => !splitSet.Contains(GetServiceName(container)))
                    .ToList();

                if (remaining.Count > 0)
                    apps.Add(BuildApp(stackKey, projectName, remaining, iconCatalog, baseUrl, settings, logger, splitServices: [.. splitServices]));
            }

            var standalone = groups.SingleOrDefault(group => group.Key is null);
            if (standalone is not null)
            {
                foreach (var container in standalone)
                {
                    apps.Add(BuildApp(AppKey.DockerContainer(container.Name), container.Name, [container], iconCatalog, baseUrl, settings, logger));
                }
            }

            var (visible, hidden) = RemoveHidden(apps, settings, selfKey);

            return (OrderApps(visible, settings), hidden);
        }

        /// <summary>
        /// Resolves the containers that make up the app a docker card key names, or an empty
        /// list if it doesn't exist: a split part covers its project's containers for that
        /// service, a stack card covers its containers minus the split-out services, and a
        /// container key covers an unlabelled container of that name.
        /// </summary>
        public static IReadOnlyList<ContainerSnapshot> ResolveApp(
            IEnumerable<ContainerSnapshot> containers, string appKey, DockerUISettings? settings)
        {
            var list = containers.ToList();

            if (!AppKey.TryDockerTarget(appKey, out var target))
                return [];

            if (target.Kind == AppKey.DockerTargetKind.Part)
                return [.. list.Where(container =>
                    string.Equals(GetProject(container), target.Project, StringComparison.Ordinal) &&
                    string.Equals(GetServiceName(container), target.Service, StringComparison.Ordinal))];

            if (target.Kind == AppKey.DockerTargetKind.Container)
            {
                var standalone = list.SingleOrDefault(container =>
                    GetProject(container) is null &&
                    string.Equals(container.Name, target.Container, StringComparison.Ordinal));

                return standalone is null ? [] : [standalone];
            }

            var group = list
                .Where(container => string.Equals(GetProject(container), target.Project, StringComparison.Ordinal))
                .ToList();

            var splitSet = GetSplitServices(group, appKey, settings).ToHashSet(StringComparer.Ordinal);

            return [.. group.Where(container => !splitSet.Contains(GetServiceName(container)))];
        }

        /// <summary>
        /// The (project, service) the given card key names when it is a split part the settings
        /// actually carry ('DockerUI:AppSplits'), or null. The join endpoint needs the pair to
        /// remove, and a part that was never split has nothing to join.
        /// </summary>
        public static (string Project, string Service)? TryResolveSplitPart(string appKey, DockerUISettings? settings)
        {
            if (!AppKey.TryDockerTarget(appKey, out var target) || target.Kind != AppKey.DockerTargetKind.Part)
                return null;

            var services = GetConfiguredSplitServices(settings, AppKey.DockerProject(target.Project!));

            return services.Contains(target.Service!, StringComparer.Ordinal)
                ? (target.Project!, target.Service!)
                : null;
        }

        /// <summary>
        /// The services the settings have split out of the stack a card key names
        /// ('DockerUI:AppSplits'), in listing order; whitespace entries and duplicates are dropped.
        /// </summary>
        public static List<string> GetConfiguredSplitServices(DockerUISettings? settings, string stackKey) =>
            [.. settings.FindSplitServices(stackKey)
                .Where(service => !string.IsNullOrWhiteSpace(service))
                .Distinct(StringComparer.Ordinal)];

        /// <summary>
        /// The services of the given project that are split out ('DockerUI:AppSplits'), in
        /// listing order and limited to services that still have containers in the project,
        /// so a stale entry (a service removed from the compose file) is ignored.
        /// </summary>
        static List<string> GetSplitServices(
            IEnumerable<ContainerSnapshot> group, string stackKey, DockerUISettings? settings) =>
            [.. GetConfiguredSplitServices(settings, stackKey)
                .Intersect(group.Select(GetServiceName), StringComparer.Ordinal)];

        public static bool IsRunningState(string state) => state is StateRunning or StateRestarting;

        /// <summary>
        /// Whether the daemon says this container is on its way up instead of settled: it is running,
        /// and its own health check has not accepted it yet, which is what the status line's
        /// <c>(health: starting)</c> says for the whole of its start period. Nothing is inferred
        /// here and nothing is remembered: the same reading that calls a container unhealthy calls
        /// this one not-ready-yet, and the marker goes away by itself when the period ends.
        /// Two states that look like this one are deliberately left out. 'restarting' is the restart
        /// policy's backoff after a non-zero exit, which <see cref="GetContainerProblem"/> already
        /// names as crash-looping - a steady failure, not a transition. And 'created' may be a
        /// container someone created and never started: with no marker in the list response that says
        /// the daemon is bringing it up, calling it a transition would be this app inventing an
        /// intention, which is the thing <see cref="AppState.Transitioning"/> exists to avoid.
        /// A graceful stop has no marker either (see <see cref="AppState.Transitioning"/>).
        /// </summary>
        static bool IsTransitioningContainer(ContainerSnapshot container) =>
            string.Equals(container.State, StateRunning, StringComparison.Ordinal) &&
                container.Status.Contains(HealthStartingMarker, StringComparison.Ordinal);

        /// <summary>
        /// The human-readable problem a container is in, or null when it looks healthy (or is
        /// merely stopped on purpose, like a paused container). The message doubles as the
        /// card's problem badge tooltip.
        /// </summary>
        static string? GetContainerProblem(ContainerSnapshot container)
        {
            switch (container.State)
            {
                case StateRunning:
                    // While running, only the daemon's unhealthy health-check verdict is a problem.
                    return container.Status.EndsWith(UnhealthySuffix, StringComparison.Ordinal)
                        ? "Unhealthy (health check failing)"
                        : null;

                case StateRestarting:
                    return TryParseStatusExitCode(container.Status, out var restartingExitCode)
                        ? $"Crash-looping (last exit code {restartingExitCode})"
                        : "Crash-looping";

                case StateExited:
                    if (!TryParseStatusExitCode(container.Status, out var exitCode) || exitCode == 0)
                        return null;

                    return exitCode == OomKilledExitCode
                        ? $"Crashed (exit code {exitCode}) — likely out of memory"
                        : $"Crashed (exit code {exitCode})";

                case StateCreated:
                    // A created container carries no exit code in the list response; it was probed.
                    return container.ExitCode is { } createdExitCode and not 0
                        ? $"Failed to start (exit code {createdExitCode})"
                        : null;

                case StateDead:
                    return "Dead (daemon could not clean up the container)";

                default:
                    return null;
            }
        }

        static bool TryParseStatusExitCode(string status, out int exitCode)
        {
            var match = CreateStatusExitCodeRegex().Match(status);
            var captured = match.Success ? match.Groups[1].Value : null;

            return int.TryParse(captured, NumberStyles.Integer, CultureInfo.InvariantCulture, out exitCode);
        }

        /// <summary>The compose project the container belongs to, or null for a standalone container.</summary>
        public static string? GetProject(ContainerSnapshot container) =>
            container.Labels.TryGetValue(ComposeProjectLabel, out var project) && !string.IsNullOrWhiteSpace(project)
                ? project
                : null;

        /// <summary>
        /// One unit of an app card as the active runtime computes it: its display name (a
        /// compose service name or a pod name), its stable identity, its image (icon lookup
        /// and display), whether it is up, whether the runtime says it is on its way up
        /// (<see cref="AppState.Transitioning"/>), and its problem (null when healthy).
        /// </summary>
        internal sealed record RuntimeAppUnit(
            string Service,
            string UnitId,
            string? Image,
            bool IsRunning,
            bool IsTransitioning,
            string? Problem);

        /// <summary>
        /// The shared card assembly both runtimes build on: the per-app display name, icon,
        /// and url overrides (a valid url override wins over the backend-resolved url), the
        /// icon fallback chain, the icon hue (the user's color override, otherwise the hue
        /// <see cref="IconHue"/> derives from the card's source and name), the aggregated
        /// state, the joined problems, and the 'new' tag. The backend supplies the units, the
        /// resolved url, and (docker only) the 'dockerui.icon' label icon.
        /// </summary>
        /// <param name="key">The card's qualified key (see <see cref="AppKey"/>): what the per-app settings are looked up by.</param>
        /// <param name="name">The name the card shows: the project name, the split-out service, the container, the workload or the pod.</param>
        /// <param name="source">The backend the app card comes from ('docker' or 'kubernetes').</param>
        /// <param name="units">The units that make up the card.</param>
        /// <param name="resolvedUrl">The url the backend resolved for the app, or null.</param>
        /// <param name="labelIcon">The icon the user pinned on the app (the 'dockerui.icon' label); null in kubernetes.</param>
        /// <param name="containerImages">The container image references the units publish (for example 'nginx:1.27'), for the catalog's image lookup.</param>
        /// <param name="iconCatalog">The built-in icon catalog.</param>
        /// <param name="settings">The current settings (per-app overrides and the 'DockerUI:Icons' catalog), when available.</param>
        /// <param name="logger">Logs invalid url overrides and builds the live icon catalog.</param>
        /// <param name="splitFrom">The key of the stack a split part was split out of; null otherwise.</param>
        /// <param name="splitServices">The services split out of the stack; null when none.</param>
        internal static AppDto AssembleApp(
            string key,
            string name,
            AppSource source,
            IReadOnlyList<RuntimeAppUnit> units,
            Uri? resolvedUrl,
            string? labelIcon,
            IReadOnlyList<string?> containerImages,
            IAppIconCatalog? iconCatalog,
            DockerUISettings? settings,
            ILogger logger,
            string? splitFrom = null,
            string[]? splitServices = null)
        {
            var liveIconCatalog = settings?.Icons is { Count: > 0 } icons ? new AppIconCatalog(icons, logger) : null;

            var services = units
                .Select(unit => new AppServiceDto(unit.Service, unit.UnitId, unit.Image, unit.IsRunning))
                .OrderBy(service => service.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // The roll-up of the units. A unit that says the runtime is bringing it up makes the card
            // 'transitioning' even while other units of the same card are already up: a card that is
            // partly up is a card in motion, and the units on the same response are what say how far
            // that motion has got. A unit that is merely down is not: that is a stopped card.
            var state = units.Any(unit => unit.IsTransitioning)
                ? AppState.Transitioning
                : units.Any(unit => unit.IsRunning)
                    ? AppState.Running
                    : AppState.Stopped;

            var perApp = settings.FindApp(key);

            // The icon override is tri-state: a path wins, an explicit empty string
            // (the user chose 'no icon') suppresses the auto-resolution, and an absent
            // override lets the label and catalogs decide.
            var icon = perApp?.Icon is { } iconOverride
                ? string.IsNullOrEmpty(iconOverride) ? null : iconOverride
                : labelIcon
                    ?? GetCatalogIcon(containerImages, liveIconCatalog)
                    ?? TryCatalogIconByName(liveIconCatalog, name)
                    ?? TryCatalogIconByName(iconCatalog, name)
                    ?? GetCatalogIcon(containerImages, iconCatalog);

            var displayName = !string.IsNullOrWhiteSpace(perApp?.Name) ? perApp.Name : name;

            // The 'new' badge is not decided here: it comes from what the dashboard observed, not
            // from what its operator set, and AppService stamps it from the state file.

            // In a multi-unit app the unit name prefixes each problem so it is clear
            // which unit is failing.
            var problems = units
                .Select(unit => (unit.Service, unit.Problem))
                .Where(pair => pair.Problem is not null)
                .ToList();

            var problem = JoinProblems(problems, units.Count);

            return new AppDto(
                key,
                name,
                displayName,
                icon,
                state,
                ResolveUrlOverride(key, perApp, logger) ?? resolvedUrl,
                services,
                source,
                perApp?.Color ?? IconHue(source, key),
                Problem: problem,
                SplitFrom: splitFrom)
            {
                SplitServices = splitServices ?? [],
                // What the operator set, not what this card shows: the edit dialog prefills from
                // these so that saving a form it did not change writes no override.
                IconOverride = perApp?.Icon,
                UrlOverride = perApp?.Url,
                ColorOverride = perApp?.Color,
            };
        }

        /// <summary>
        /// Builds the docker app card for one project (or one standalone container): its
        /// containers as units, its published-port url, and its label icon, assembled by
        /// the shared <see cref="AssembleApp"/>.
        /// </summary>
        /// <param name="key">The card's qualified key ('Docker:&lt;project&gt;', a part's 'Docker:&lt;project&gt;:&lt;service&gt;', or 'Docker:Container:&lt;name&gt;').</param>
        /// <param name="name">The name the card shows: the project, the split-out service, or the container.</param>
        /// <param name="containers">The containers that make up the card.</param>
        /// <param name="iconCatalog">The built-in icon catalog.</param>
        /// <param name="baseUrl">The dashboard's base url, used to resolve the app url.</param>
        /// <param name="settings">The current settings (per-app overrides and splits), when available.</param>
        /// <param name="logger">Logs invalid url overrides.</param>
        /// <param name="splitFrom">The key of the stack a split part was split out of; null otherwise.</param>
        /// <param name="splitServices">The services split out of the stack; null when none.</param>
        static AppDto BuildApp(
            string key,
            string name,
            List<ContainerSnapshot> containers,
            IAppIconCatalog? iconCatalog,
            Uri? baseUrl,
            DockerUISettings? settings,
            ILogger logger,
            string? splitFrom = null,
            string[]? splitServices = null)
        {
            var units = containers
                .Select(container => new RuntimeAppUnit(
                    GetServiceName(container),
                    container.Id,
                    container.Image,
                    IsRunningState(container.State),
                    IsTransitioningContainer(container),
                    GetContainerProblem(container)))
                .ToList();

            // The stack is walked in service-name order — the order the card lists its services in.
            // Which container's label or image decides a card's icon is a decision the operator reads
            // as stable, so it may not depend on the order the daemon happens to answer a container
            // list in, which changes across recreations (compose creates them in parallel).
            var inServiceOrder = containers
                .OrderBy(GetServiceName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var labelIcon = inServiceOrder
                .Select(GetIcon)
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

            return AssembleApp(
                key,
                name,
                AppSource.Docker,
                units,
                ResolveUrl(containers, baseUrl),
                labelIcon,
                [.. inServiceOrder.Select(container => container.Image)],
                iconCatalog,
                settings,
                logger,
                splitFrom: splitFrom,
                splitServices: splitServices);
        }

        /// <summary>
        /// The per-app url override, when set and a valid absolute URL; otherwise null, so
        /// the caller falls back to its own resolution. An invalid override is logged.
        /// Shared by the runtimes, which resolve the fallback differently.
        /// </summary>
        internal static Uri? ResolveUrlOverride(string appKey, AppUserSettings? perApp, ILogger logger)
        {
            if (perApp?.Url is { Length: > 0 } && Uri.TryCreate(perApp.Url, UriKind.Absolute, out var url))
            {
                return url;
            }

            if (perApp?.Url is { Length: > 0 })
                LogInvalidUrlOverride(logger, perApp.Url, appKey);

            return null;
        }

        [LoggerMessage(
            Level = LogLevel.Warning,
            Message = "The url override '{Url}' for app '{App}' is not a valid absolute URL; ignoring it.")]
        static partial void LogInvalidUrlOverride(ILogger logger, string url, string app);

        /// <summary>
        /// Best-effort URL of the app, derived from its running containers' published ports.
        /// The host comes from <paramref name="baseUrl"/> (the base URL of the dashboard
        /// itself), so the link works for whoever is browsing the dashboard.
        /// </summary>
        public static Uri? ResolveUrl(IReadOnlyList<ContainerSnapshot> containers, Uri? baseUrl = null)
        {
            var publishedPorts = containers
                .Where(container => IsRunningState(container.State))
                .SelectMany(container => container.Ports)
                .Where(port => port.Protocol == "tcp" && port.PublicPort is > 0)
                .Select(port => port.PublicPort!.Value)
                .ToHashSet();

            if (publishedPorts.Count == 0)
                return null;

            var preferred = PreferredWebPorts.FirstOrDefault(publishedPorts.Contains);
            var port = preferred != 0 ? preferred : publishedPorts.Min();
            var host = baseUrl?.Host ?? "localhost";

            // The scheme follows the port the container published, because that is what answers on it: only
            // 443 and 8443 are called tls here, and that is a convention, not a fact about the workload. A
            // published 80 or a high port has no certificate anything verifies, and a guessed https would make
            // the card's url a page that does not open.
#pragma warning disable S5332 // The scheme is derived from the published port that answers, not from a default: an unencrypted link is what a published 80 or a high port is.
            return port switch
            {
                80 => new Uri($"http://{host}"),
                443 => new Uri($"https://{host}"),
                8443 => new Uri($"https://{host}:8443"),
                _ => new Uri($"http://{host}:{port}"),
            };
#pragma warning restore S5332
        }

        /// <summary>
        /// Splits the built apps into visible and hidden, hiding the backend's own app (the
        /// dashboard, which cannot manage itself from its own grid) and the apps the
        /// settings mark hidden. Shared by the runtimes; <paramref name="selfKey"/> is the
        /// card key of the backend's own app (its compose project or its workload).
        /// </summary>
        internal static (IReadOnlyList<AppDto> Visible, IReadOnlyList<AppDto> Hidden) RemoveHidden(
            IReadOnlyList<AppDto> apps, DockerUISettings? settings, string? selfKey)
        {
            var visible = new List<AppDto>();
            var hidden = new List<AppDto>();

            foreach (var app in apps)
            {
                var isSelf = selfKey is not null && string.Equals(app.Key, selfKey, StringComparison.Ordinal);
                var isHidden = isSelf || settings.FindApp(app.Key)?.Hidden == true;

                (isHidden ? hidden : visible).Add(app);
            }

            return (visible, hidden);
        }

        internal static List<AppDto> OrderApps(IReadOnlyList<AppDto> apps, DockerUISettings? settings)
        {
            var order = settings?.Order;

            if (order is null || order.Count == 0)
                return [.. apps.OrderBy(app => app.Name, StringComparer.OrdinalIgnoreCase)];

            var remaining = new List<AppDto>(apps);
            var ordered = new List<AppDto>();

            // Ordered by card key: two cards may share one name, and the order list is
            // written by the dashboard from the keys it was served.
            foreach (var key in order.Distinct(StringComparer.Ordinal))
            {
                var index = remaining.FindIndex(app => string.Equals(app.Key, key, StringComparison.Ordinal));

                if (index >= 0)
                {
                    ordered.Add(remaining[index]);
                    remaining.RemoveAt(index);
                }
            }

            ordered.AddRange(remaining.OrderBy(app => app.Name, StringComparer.OrdinalIgnoreCase));

            return ordered;
        }

        /// <summary>The compose service name, or the container name for a standalone container.</summary>
        public static string GetServiceName(ContainerSnapshot container) =>
            container.Labels.TryGetValue(ComposeServiceLabel, out var service) && !string.IsNullOrWhiteSpace(service)
                ? service
                : container.Name;

        static string? GetIcon(ContainerSnapshot container) =>
            container.Labels.TryGetValue(IconLabel, out var icon) && !string.IsNullOrWhiteSpace(icon)
                ? icon
                : null;

        /// <summary>
        /// Asks one catalog for the icon of the name a card shows. The catalog is keyed by catalog app id, so this
        /// is that name matched against app ids - the exact normalized form first, then a similar one. The same
        /// helper answers a card build and a suggestion (see <c>GetSuggestedIconEndpoint</c>), which is why the two
        /// name their input the same way.
        /// </summary>
        static string? TryCatalogIconByName(IAppIconCatalog? iconCatalog, string cardName) =>
            iconCatalog is not null && iconCatalog.TryGetIconForName(cardName, out var icon)
                ? icon
                : null;

        /// <summary>The icon for the first container image reference the catalog recognizes.</summary>
        internal static string? GetCatalogIcon(IReadOnlyList<string?> containerImages, IAppIconCatalog? iconCatalog) =>
            iconCatalog is null
                ? null
                : containerImages
                    .Select(containerImage => iconCatalog.TryGetIcon(containerImage, out var icon) ? icon : null)
                    .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        /// <summary>
        /// Joins the problems of a multi-unit app, prefixing each with its unit's name so it
        /// is clear which unit is failing; a single unit's problem stands alone. Shared by
        /// the runtimes.
        /// </summary>
        internal static string? JoinProblems(IReadOnlyList<(string Service, string? Problem)> problems, int unitCount) =>
            problems.Count == 0
                ? null
                : unitCount == 1
                    ? problems[0].Problem
                    : string.Join(
                        "; ",
                        problems
                            .OrderBy(pair => pair.Service, StringComparer.OrdinalIgnoreCase)
                            .Select(pair => $"{pair.Service}: {pair.Problem}"));
    }
}
