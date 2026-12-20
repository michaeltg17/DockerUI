using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Api.Domain;
using Api.Features.Apps.Icons;
using Api.Features.Apps.Models;
using Api.Settings;

namespace Api.Features.Apps
{
    /// <summary>
    /// Pure grouping logic that turns a flat list of container snapshots into apps.
    /// Compose projects are detected via the 'com.docker.compose.project' label;
    /// containers without it become standalone apps named after the container.
    /// </summary>
    internal static partial class AppCatalog
    {
        public const string ComposeProjectLabel = "com.docker.compose.project";
        public const string ComposeServiceLabel = "com.docker.compose.service";
        public const string IconLabel = "dockerui.icon";

        /// <summary>
        /// The character that joins a project name and a service name in a split part's name
        /// ('web-stack-nginx'): the part's identity, used by the API routes, search, and order.
        /// </summary>
        public const char PartNameSeparator = '-';

        /// <summary>The name of the card a service split out of the given project gets.</summary>
        public static string PartName(string project, string service) => $"{project}{PartNameSeparator}{service}";

        /// <summary>The number of possible icon hues: a hue is an integer in [0, IconHueCount).</summary>
        const int IconHueCount = 360;

        // Prefix of the hashed hue input, so this encoding can never collide with another use
        // of a hash, and a future change of the input shape gets a new prefix instead.
        const string IconHueDomainPrefix = "docker-ui.icon-hue.v1\0";

        /// <summary>
        /// The icon hue of a card: a pure function of (source, name), so the same card always
        /// gets the same hue and nothing has to be persisted to keep it stable — a stack that is
        /// removed and recreated comes back in its own color, and no hue is ever written to the
        /// settings file. A user-set 'DockerUI:Apps.&lt;name&gt;.Color' overrides it. The hue is
        /// decoration, so changing this function only re-colors the default cards.
        /// </summary>
        public static int IconHue(AppSource source, string name)
        {
            // The source token is the one the API puts on the wire (JsonStringEnumConverter
            // with the camelCase policy), so the hue can be re-derived from what a client sees.
            var digest = SHA256.HashData(
                Encoding.UTF8.GetBytes($"{IconHueDomainPrefix}{JsonNamingPolicy.CamelCase.ConvertName(source.ToString())}\0{name}"));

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
            string? selfProject = null)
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
                var splitServices = GetSplitServices(group, projectName, settings);
                var splitSet = splitServices.ToHashSet(StringComparer.Ordinal);

                // One card per split-out service (all its replicas grouped under it); the
                // stack card covers only the remaining containers.
                foreach (var service in splitServices)
                {
                    var part = group
                        .Where(container => string.Equals(GetServiceName(container), service, StringComparison.Ordinal))
                        .ToList();

                    apps.Add(BuildApp(
                        PartName(projectName, service),
                        part,
                        iconCatalog,
                        baseUrl,
                        settings,
                        logger,
                        cardName: service,
                        splitFrom: projectName));
                }

                var remaining = group
                    .Where(container => !splitSet.Contains(GetServiceName(container)))
                    .ToList();

                if (remaining.Count > 0)
                    apps.Add(BuildApp(projectName, remaining, iconCatalog, baseUrl, settings, logger, splitServices: [.. splitServices]));
            }

            var standalone = groups.SingleOrDefault(group => group.Key is null);
            if (standalone is not null)
            {
                foreach (var container in standalone)
                {
                    apps.Add(BuildApp(container.Name, [container], iconCatalog, baseUrl, settings, logger));
                }
            }

            var (visible, hidden) = RemoveHidden(apps, settings, selfProject);

            return (OrderApps(visible, settings), hidden);
        }

        /// <summary>
        /// Resolves the containers that make up the given app, or an empty list if it doesn't
        /// exist: a split part ('project-service') covers that service's containers, and a
        /// stack's card covers its containers minus the split-out services.
        /// </summary>
        public static IReadOnlyList<ContainerSnapshot> ResolveApp(
            IEnumerable<ContainerSnapshot> containers, string appName, DockerUISettings? settings)
        {
            var list = containers.ToList();
            var groups = list.GroupBy(GetProject).ToList();

            if (TryResolvePartName(appName, settings) is { } part)
            {
                var project = groups.SingleOrDefault(group => group.Key == part.Project);

                return project is null
                    ? []
                    : [.. project.Where(container => string.Equals(GetServiceName(container), part.Service, StringComparison.Ordinal))];
            }

            var group = groups.SingleOrDefault(group => group.Key == appName);

            if (group is not null)
            {
                var splitSet = GetSplitServices([.. group], appName, settings).ToHashSet(StringComparer.Ordinal);
                return [.. group.Where(container => !splitSet.Contains(GetServiceName(container)))];
            }

            var standalone = list.SingleOrDefault(container =>
                GetProject(container) is null &&
                string.Equals(container.Name, appName, StringComparison.Ordinal));

            return standalone is null
                ? []
                : [standalone];
        }

        /// <summary>
        /// The (project, service) a split part's name refers to, from the split list, or null
        /// when the name is not a part: the backend knows the part names from
        /// 'DockerUI:AppSplits', so no string parsing is needed to find them.
        /// </summary>
        public static (string Project, string Service)? TryResolvePartName(string appName, DockerUISettings? settings)
        {
            if (settings?.AppSplits is { } splits)
            {
                foreach (var (project, services) in splits)
                {
                    foreach (var service in services)
                    {
                        if (string.Equals(PartName(project, service), appName, StringComparison.Ordinal))
                            return (project, service);
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// The services the settings have split out of the given project ('DockerUI:AppSplits'),
        /// in listing order; whitespace entries and duplicates are dropped.
        /// </summary>
        public static List<string> GetConfiguredSplitServices(DockerUISettings? settings, string project) =>
            settings?.AppSplits is { } splits && splits.TryGetValue(project, out var services)
                ? [.. services.Where(service => !string.IsNullOrWhiteSpace(service)).Distinct(StringComparer.Ordinal)]
                : [];

        /// <summary>
        /// The services of the given project that are split out ('DockerUI:AppSplits'), in
        /// listing order and limited to services that still have containers in the project,
        /// so a stale entry (a service removed from the compose file) is ignored.
        /// </summary>
        static List<string> GetSplitServices(
            IEnumerable<ContainerSnapshot> group, string projectName, DockerUISettings? settings) =>
            [.. GetConfiguredSplitServices(settings, projectName)
                .Intersect(group.Select(GetServiceName), StringComparer.Ordinal)];

        public static bool IsRunningState(string state) => state is StateRunning or StateRestarting;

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
        /// and display), its running state, and its problem (null when healthy).
        /// </summary>
        internal sealed record RuntimeAppUnit(
            string Service,
            string UnitId,
            string? Image,
            bool IsRunning,
            string? Problem);

        /// <summary>
        /// The shared card assembly both runtimes build on: the per-app display name, icon,
        /// and url overrides (a valid url override wins over the backend-resolved url), the
        /// icon fallback chain, the icon hue (the user's color override, otherwise the hue
        /// <see cref="IconHue"/> derives from the card's source and name), the aggregated
        /// state, the joined problems, and the 'new' tag. The backend supplies the units, the
        /// resolved url, and (docker only) the 'dockerui.icon' label icon.
        /// </summary>
        /// <param name="name">The app's identity: the project name, a part's 'project-service' name, the container name, the workload name, or the pod name.</param>
        /// <param name="source">The backend the app card comes from ('docker' or 'kubernetes').</param>
        /// <param name="units">The units that make up the card.</param>
        /// <param name="resolvedUrl">The url the backend resolved for the app, or null.</param>
        /// <param name="labelIcon">The icon the user pinned on the app (the 'dockerui.icon' label); null in kubernetes.</param>
        /// <param name="images">The unit images, for the icon catalog's image lookup.</param>
        /// <param name="iconCatalog">The built-in icon catalog.</param>
        /// <param name="settings">The current settings (per-app overrides and the 'DockerUI:Icons' catalog), when available.</param>
        /// <param name="logger">Logs invalid url overrides and builds the live icon catalog.</param>
        /// <param name="cardName">
        /// The name the card shows (and the icon catalog's name lookup uses) for a split
        /// part: the plain service name, unlike the part's 'project-service' identity.
        /// </param>
        /// <param name="splitFrom">The project a split part was split out of; null otherwise.</param>
        /// <param name="splitServices">The services split out of the stack; null when none.</param>
        internal static AppDto AssembleApp(
            string name,
            AppSource source,
            IReadOnlyList<RuntimeAppUnit> units,
            Uri? resolvedUrl,
            string? labelIcon,
            IReadOnlyList<string?> images,
            IAppIconCatalog? iconCatalog,
            DockerUISettings? settings,
            ILogger logger,
            string? cardName = null,
            string? splitFrom = null,
            string[]? splitServices = null)
        {
            var liveIconCatalog = settings?.Icons is { Count: > 0 } icons ? new AppIconCatalog(icons, logger) : null;

            var services = units
                .Select(unit => new AppServiceDto(unit.Service, unit.UnitId, unit.Image, unit.IsRunning))
                .OrderBy(service => service.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var state = units.Any(unit => unit.IsRunning)
                ? AppState.Running
                : AppState.Stopped;

            var perApp = settings?.Apps is { } apps && apps.TryGetValue(name, out var appSettings)
                ? appSettings
                : null;

            // A split part resolves its name-based icon lookups from the service name
            // (the card title), not from its 'project-service' identity.
            var lookupName = cardName ?? name;

            // The icon override is tri-state: a path wins, an explicit empty string
            // (the user chose 'no icon') suppresses the auto-resolution, and an absent
            // override lets the label and catalogs decide.
            var icon = perApp?.Icon is { } iconOverride
                ? string.IsNullOrEmpty(iconOverride) ? null : iconOverride
                : labelIcon
                    ?? GetCatalogIcon(images, liveIconCatalog)
                    ?? TryNameIcon(liveIconCatalog, lookupName)
                    ?? TryNameIcon(iconCatalog, lookupName)
                    ?? GetCatalogIcon(images, iconCatalog);

            var displayName = !string.IsNullOrWhiteSpace(perApp?.Name) ? perApp.Name : lookupName;

            var isNew = IsNewApp(name, perApp, settings);

            // In a multi-unit app the unit name prefixes each problem so it is clear
            // which unit is failing.
            var problems = units
                .Select(unit => (unit.Service, unit.Problem))
                .Where(pair => pair.Problem is not null)
                .ToList();

            var problem = JoinProblems(problems, units.Count);

            return new AppDto(
                name,
                displayName,
                icon,
                state,
                ResolveUrlOverride(name, perApp, logger) ?? resolvedUrl,
                services,
                source,
                perApp?.Color ?? IconHue(source, name),
                IsNew: isNew,
                Problem: problem,
                SplitFrom: splitFrom)
            {
                SplitServices = splitServices ?? [],
            };
        }

        /// <summary>
        /// Builds the docker app card for one project (or one standalone container): its
        /// containers as units, its published-port url, and its label icon, assembled by
        /// the shared <see cref="AssembleApp"/>.
        /// </summary>
        /// <param name="name">The app's identity: the project name, a part's 'project-service' name, or the container name.</param>
        /// <param name="containers">The containers that make up the card.</param>
        /// <param name="iconCatalog">The built-in icon catalog.</param>
        /// <param name="baseUrl">The dashboard's base url, used to resolve the app url.</param>
        /// <param name="settings">The current settings (per-app overrides and splits), when available.</param>
        /// <param name="logger">Logs invalid url overrides.</param>
        /// <param name="cardName">The card title for a split part: the plain service name.</param>
        /// <param name="splitFrom">The project a split part was split out of; null otherwise.</param>
        /// <param name="splitServices">The services split out of the stack; null when none.</param>
        static AppDto BuildApp(
            string name,
            List<ContainerSnapshot> containers,
            IAppIconCatalog? iconCatalog,
            Uri? baseUrl,
            DockerUISettings? settings,
            ILogger logger,
            string? cardName = null,
            string? splitFrom = null,
            string[]? splitServices = null)
        {
            var units = containers
                .Select(container => new RuntimeAppUnit(
                    GetServiceName(container),
                    container.Id,
                    container.Image,
                    IsRunningState(container.State),
                    GetContainerProblem(container)))
                .ToList();

            var labelIcon = containers
                .Select(GetIcon)
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

            return AssembleApp(
                name,
                AppSource.Docker,
                units,
                ResolveUrl(containers, baseUrl),
                labelIcon,
                [.. containers.Select(container => container.Image)],
                iconCatalog,
                settings,
                logger,
                cardName: cardName,
                splitFrom: splitFrom,
                splitServices: splitServices);
        }

        /// <summary>
        /// The per-app url override, when set and a valid absolute URL; otherwise null, so
        /// the caller falls back to its own resolution. An invalid override is logged.
        /// Shared by the runtimes, which resolve the fallback differently.
        /// </summary>
        internal static Uri? ResolveUrlOverride(string appName, AppUserSettings? perApp, ILogger logger)
        {
            if (perApp?.Url is { Length: > 0 } && Uri.TryCreate(perApp.Url, UriKind.Absolute, out var url))
            {
                return url;
            }

            if (perApp?.Url is { Length: > 0 })
                LogInvalidUrlOverride(logger, perApp.Url, appName);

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

            return port switch
            {
                80 => new Uri($"http://{host}"),
                443 => new Uri($"https://{host}"),
                8443 => new Uri($"https://{host}:8443"),
                _ => new Uri($"http://{host}:{port}"),
            };
        }

        /// <summary>
        /// Splits the built apps into visible and hidden, hiding the backend's own app (the
        /// dashboard, which cannot manage itself from its own grid) and the apps the
        /// settings mark hidden. Shared by the runtimes; <paramref name="selfApp"/> is the
        /// backend's own app name (the docker project or the kubernetes workload).
        /// </summary>
        internal static (IReadOnlyList<AppDto> Visible, IReadOnlyList<AppDto> Hidden) RemoveHidden(
            IReadOnlyList<AppDto> apps, DockerUISettings? settings, string? selfApp)
        {
            var appSettings = settings?.Apps;
            var visible = new List<AppDto>();
            var hidden = new List<AppDto>();

            foreach (var app in apps)
            {
                var isSelf = selfApp is not null && string.Equals(app.Name, selfApp, StringComparison.Ordinal);
                var isHidden = isSelf
                    || (appSettings is not null && appSettings.TryGetValue(app.Name, out var perApp) && perApp.Hidden);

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

            foreach (var name in order.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var index = remaining.FindIndex(app => string.Equals(app.Name, name, StringComparison.OrdinalIgnoreCase));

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

        /// <summary>Matches the app name against the icon catalog (exact match, then fuzzy).</summary>
        static string? TryNameIcon(IAppIconCatalog? iconCatalog, string name) =>
            iconCatalog is not null && iconCatalog.TryGetIconForName(name, out var icon)
                ? icon
                : null;

        /// <summary>Falls back to the first image that the icon catalog recognizes.</summary>
        internal static string? GetCatalogIcon(IReadOnlyList<string?> images, IAppIconCatalog? iconCatalog) =>
            iconCatalog is null
                ? null
                : images
                    .Select(image => iconCatalog.TryGetIcon(image, out var icon) ? icon : null)
                    .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        /// <summary>
        /// The 'new' tag: an app outside the observed-apps baseline was detected after the
        /// dashboard's first observation; one inside it stays tagged only while its settings
        /// carry the flag (set on detection, cleared on the first interaction). An absent
        /// baseline is the dashboard's first observation, which tags nothing. Shared by the
        /// runtimes.
        /// </summary>
        internal static bool IsNewApp(string name, AppUserSettings? perApp, DockerUISettings? settings) =>
            (perApp?.New ?? false) ||
            (settings?.KnownApps is { } knownApps && !knownApps.Contains(name));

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
