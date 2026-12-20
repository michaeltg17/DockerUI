using Api.Domain;
using Api.Exceptions;
using Api.Features.Apps.Icons;
using Api.Features.Apps.Runtime;
using Api.Features.Settings;
using Api.Features.Shortcuts;
using Api.Settings;

namespace Api.Features.Apps
{
    /// <summary>
    /// Shared app operations: the full app list (apps of the active runtime plus user
    /// shortcuts) and the app resolution the app endpoints build on. The runtime-specific
    /// mechanics (snapshots, actions, logs, self-detection) live in the active
    /// <see cref="IAppRuntime"/>; this service adds the dashboard-level concerns: shortcuts,
    /// the base url, the per-card settings (<see cref="SettingsStore"/>: name, icon, url and
    /// color overrides) and the dashboard's own observations (<see cref="AppStateStore"/>: the
    /// card baseline behind the 'new' badge). Icon hues are not a setting: AppCatalog.IconHue
    /// derives them.
    /// </summary>
    internal sealed partial class AppService(
        IAppRuntime runtime,
        IAppIconCatalog iconCatalog,
        SettingsStore settingsStore,
        AppStateStore appStateStore,
        AppBaseUrlTracker baseUrlTracker,
        IHttpContextAccessor httpContextAccessor,
        ShortcutStore shortcutStore,
        ILogger<AppService> logger)
    {
        public async Task<IReadOnlyList<AppDto>> GetAppsAsync(CancellationToken cancellationToken = default)
        {
            var settings = settingsStore.Current;

            // The badges are read from the state as it stands when the list is built, before this same
            // build extends it: a card the dashboard has never seen is tagged by the observation that
            // first saw it, and stays tagged by the flag that observation writes.
            var observed = appStateStore.Current;
            var selfKey = await runtime.GetSelfAppAsync(cancellationToken).ConfigureAwait(false);
            var (visible, hidden) = await runtime.BuildAppsAsync(
                ResolveBaseUrl(settings),
                settings,
                logger,
                iconCatalog,
                selfKey,
                cancellationToken).ConfigureAwait(false);
            var apps = WithNewBadges(visible, observed).ToList();

            // The baseline and the 'new' flags cover hidden apps too: the dashboard
            // observes them even though the dashboard card list does not show them.
            PersistAppNewness(apps.Concat(hidden));

            var (shortcutApps, _) = BuildShortcutApps();
            apps.AddRange(shortcutApps);

            return AppCatalog.OrderApps(apps, settings);
        }

        /// <summary>The apps currently hidden from the dashboard: hidden apps and hidden shortcuts.</summary>
        public async Task<IReadOnlyList<AppDto>> GetHiddenAppsAsync(CancellationToken cancellationToken = default)
        {
            var settings = settingsStore.Current;
            var observed = appStateStore.Current;
            var selfKey = await runtime.GetSelfAppAsync(cancellationToken).ConfigureAwait(false);
            var (_, hidden) = await runtime.BuildAppsAsync(
                ResolveBaseUrl(settings),
                settings,
                logger,
                iconCatalog,
                selfKey,
                cancellationToken).ConfigureAwait(false);

            // The runtime's own app is always hidden with no way to show it, so it is not listed.
            var hiddenApps = hidden
                .Where(app => !string.Equals(app.Key, selfKey, StringComparison.Ordinal))
                .ToList();

            var (_, hiddenShortcuts) = BuildShortcutApps();

            return AppCatalog.OrderApps([.. WithNewBadges(hiddenApps, observed), .. hiddenShortcuts], settings);
        }

        public async Task<AppDto> GetAppAsync(string appKey, CancellationToken cancellationToken)
        {
            var apps = await GetAppsAsync(cancellationToken).ConfigureAwait(false);
            return apps.SingleOrDefault(app => app.Key == appKey)
                ?? throw new AppNotFoundException(appKey);
        }

        /// <summary>
        /// The runtime units that make up the given app (hidden or not): the units the
        /// start/stop/restart and logs endpoints act on. 404s when the app does not exist.
        /// </summary>
        public async Task<IReadOnlyList<RuntimeUnit>> ResolveAppUnitsAsync(string appKey, CancellationToken cancellationToken)
        {
            var targets = await runtime.ResolveAppAsync(appKey, settingsStore.Current, cancellationToken).ConfigureAwait(false);

            return targets.Count == 0
                ? throw new AppNotFoundException(appKey)
                : targets;
        }

        /// <summary>Whether a runtime app (hidden or not) exists under the given card key.</summary>
        public async Task<bool> TryResolveAppAsync(string appKey, CancellationToken cancellationToken)
        {
            var targets = await runtime.ResolveAppAsync(appKey, settingsStore.Current, cancellationToken).ConfigureAwait(false);
            return targets.Count > 0;
        }

        /// <summary>The app the dashboard runs in the active runtime, or null when it does not.</summary>
        public Task<string?> GetSelfAppAsync(CancellationToken cancellationToken) =>
            runtime.GetSelfAppAsync(cancellationToken);

        /// <summary>
        /// The compose project the given app belongs to (a stack, or a split part of one),
        /// or null when it has none: standalone containers, and every kubernetes app.
        /// </summary>
        public Task<string?> GetAppProjectAsync(string appKey, CancellationToken cancellationToken) =>
            runtime.GetAppProjectAsync(appKey, settingsStore.Current, cancellationToken);

        /// <summary>
        /// The (host, port) addresses running runtime apps are reachable on: the dashboard
        /// base host crossed with the apps' published ports (docker) or NodePorts
        /// (kubernetes). Lets the LAN scan skip what the runtime flow already shows.
        /// </summary>
        public Task<HashSet<(string Host, int Port)>> GetReachableAddressesAsync(
            CancellationToken cancellationToken = default) =>
            runtime.GetReachableAddressesAsync(ResolveBaseUrl(settingsStore.Current), cancellationToken);

        /// <summary>The recent logs of the dashboard's own app, or null when it does not run in the active runtime.</summary>
        public Task<string?> ReadSelfLogsAsync(CancellationToken cancellationToken) =>
            runtime.ReadSelfLogsAsync(cancellationToken);

        /// <summary>User-defined shortcuts, surfaced as always-available apps in the same grid as the runtime apps.</summary>
        (IReadOnlyList<AppDto> Visible, IReadOnlyList<AppDto> Hidden) BuildShortcutApps()
        {
            var shortcuts = shortcutStore.Load().ToList();

            var visible = new List<AppDto>();
            var hidden = new List<AppDto>();

            foreach (var shortcut in shortcuts)
            {
                if (!Uri.TryCreate(shortcut.Url, UriKind.Absolute, out var url))
                    continue;

                // A shortcut's source is part of its hue input, so a lan card and a manual
                // card of the same name are colored independently, like runtime cards are.
                var source = shortcut.Source == ShortcutSource.Lan ? AppSource.Lan : AppSource.Shortcut;
                var key = AppKey.ForShortcut(shortcut);

                var app = new AppDto(
                    key,
                    shortcut.Name,
                    shortcut.DisplayName ?? shortcut.Name,
                    string.IsNullOrWhiteSpace(shortcut.Icon) ? null : shortcut.Icon,
                    AppState.Running,
                    url,
                    [],
                    source,
                    AppCatalog.IconHue(source, key));

                (shortcut.Hidden ? hidden : visible).Add(app);
            }

            return (visible, hidden);
        }

        /// <summary>
        /// Makes the 'new' observation durable in the dashboard's own state file: the first app list
        /// built records every card it sees (so none of them is tagged), and every later build appends
        /// the card keys it has not seen, tagging those 'new' until the first interaction clears the
        /// flag. Runs on every build (the monitor polls constantly), so a steady state must be a no-op,
        /// and a transient write failure must not break the app list: an unpersisted observation is
        /// simply persisted again on the next build.
        /// </summary>
        void PersistAppNewness(IEnumerable<AppDto> apps)
        {
            var keys = apps
                .Where(app => app.Source == runtime.Source)
                .Select(app => app.Key)
                .ToList();

            if (keys.Count == 0)
                return;

            try
            {
                appStateStore.MarkAppsObserved(keys);
            }
            catch (IOException)
            {
                LogAppNewnessNotPersisted(logger);
            }
        }

        /// <summary>
        /// Stamps the 'new' badge of runtime cards from the observed state (see
        /// <see cref="ObservedState.IsNewCard"/>). Called only with cards the active runtime built:
        /// shortcuts and lan cards are not part of the observation, so they are never tagged.
        /// </summary>
        static IReadOnlyList<AppDto> WithNewBadges(IReadOnlyList<AppDto> apps, ObservedState? observed) =>
            [.. apps.Select(app => app with { IsNew = observed?.IsNewCard(app.Key) ?? false })];

        /// <summary>
        /// Resolves the base URL used to build app links: 'DockerUI:BaseUrl' wins;
        /// otherwise the current client request is used (and remembered); otherwise
        /// the last client seen (used by background broadcasts). With none of those,
        /// URLs fall back to 'localhost'.
        /// </summary>
        Uri? ResolveBaseUrl(DockerUISettings? settings)
        {
            var baseUrl = settings?.BaseUrl;

            if (!string.IsNullOrWhiteSpace(baseUrl) &&
                Uri.TryCreate(baseUrl, UriKind.Absolute, out var configured))
            {
                return configured;
            }

            var request = httpContextAccessor.HttpContext?.Request;

            if (request is not null)
            {
                var requestBaseUrl = new Uri($"{request.Scheme}://{request.Host.Value}");
                baseUrlTracker.Set(requestBaseUrl);
                return requestBaseUrl;
            }

            return baseUrlTracker.Current;
        }

        [LoggerMessage(
            Level = LogLevel.Warning,
            Message = "The observed cards could not be persisted to the app state file (unexpected now that boot verified the state directory is writable); the 'new' observation is persisted again on the next build.")]
        static partial void LogAppNewnessNotPersisted(ILogger logger);
    }
}
