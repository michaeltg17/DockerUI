using DockerUI.Api.Domain;
using DockerUI.Api.Exceptions;
using DockerUI.Api.Features.Apps.Icons;
using DockerUI.Api.Features.Apps.Runtime;
using DockerUI.Api.Features.Settings;
using DockerUI.Api.Features.Shortcuts;
using DockerUI.Api.Settings;

namespace DockerUI.Api.Features.Apps
{
    /// <summary>
    /// Shared app operations: the full app list (apps of the active runtime plus user
    /// shortcuts) and the app resolution the app endpoints build on. The runtime-specific
    /// mechanics (snapshots, actions, logs, self-detection) live in the active
    /// <see cref="IAppRuntime"/>; this service adds the dashboard-level concerns: shortcuts,
    /// the base url, the per-card settings (<see cref="SettingsStore"/>: name, icon, url and
    /// color overrides) and the dashboard's own observations (<see cref="AppStateStore"/>: the
    /// card baseline behind the 'new' badge). A card's color is a setting only when a person chose it;
    /// every default is derived (AppCatalog.IconHue), so nothing the app decides is ever stored.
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
        /// <summary>
        /// The split settings found describing no card by the previous build of the app list, kept so the
        /// next build can act on them instead of this one. In memory only, never on disk - it is a second
        /// look, not a record - and guarded because the app list is built by the monitor and by requests at
        /// the same time. A restart starts the two looks again, which is the safe direction: it delays a
        /// removal, it never causes one.
        /// </summary>
        readonly Lock splitGate = new();
        HashSet<(string StackKey, string Service)> unconfirmedSplits = [];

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

            // The cards the runtime does not build are tagged from the same observation: a shortcut
            // someone just added and a service a scan just found look new exactly like a stack that was
            // just deployed, which is the cue that makes a new card findable in the grid.
            var (shortcutApps, hiddenShortcutApps) = BuildShortcutApps(observed);
            apps.AddRange(shortcutApps);

            // The baseline and the 'new' flags cover hidden apps too: the dashboard
            // observes them even though the dashboard card list does not show them.
            PersistAppNewness(apps.Concat(hidden).Concat(hiddenShortcutApps));

            // The same list of cards is the evidence for what the split settings still describe.
            PruneStaleSplits(apps.Concat(hidden), settings);

            return AppCatalog.OrderApps(apps, settings);
        }

        /// <summary>
        /// Removes what 'DockerUI:AppSplits' says about a service that has no card, so the settings file
        /// carries no split that is not in effect. A split <em>is</em> in effect exactly when its part card
        /// exists - <see cref="AppCatalog"/> builds one for every configured service that has containers and
        /// none for a service that has none - so the cards this build just made are the whole evidence, and
        /// no second read of the daemon is needed. Visible and hidden cards both count: a hidden card's
        /// containers are as real as any other's, and its split is still the person's decision.
        ///
        /// Two things are deliberately not treated as stale:
        /// <list type="bullet">
        /// <item><description>A stack with no card at all keeps its entry. That entry is not wrong, it is
        /// dormant: it says how the stack is laid out if it comes back, which is what every other per-card
        /// setting of a stack that is gone says too (its colour, its name, its hidden state). Removing it
        /// would quietly cost a redeployed stack the layout its operator chose.</description></item>
        /// <item><description>A service that is missing from one build is only remembered, not removed. A
        /// compose recreate - <c>docker compose up -d</c> after an edit, one service restarted - leaves that
        /// service with no container for a moment, and one build's absence is a baseline, not a change: the
        /// same rule the newness baseline and the settings-file watch follow. A service the compose file
        /// really dropped is missing from every build, so it is removed on the second one.</description></item>
        /// </list>
        ///
        /// Reading a stale entry was already harmless for the dashboard, so this is not a correctness fix -
        /// it is the settings file kept honest about what is in effect, which is the whole value of a file
        /// someone reads and diffs. Splitting is a docker concept, so a kubernetes deployment is left alone.
        /// </summary>
        void PruneStaleSplits(IEnumerable<AppDto> cards, DockerUISettings? settings)
        {
            if (settings is null ||
                settings.AppSplits is not { Count: > 0 } ||
                !string.Equals(settings.Backend, DockerUISettings.BackendDocker, StringComparison.Ordinal))
            {
                return;
            }

            var stackCards = new HashSet<string>(StringComparer.Ordinal);
            var partCards = new HashSet<string>(StringComparer.Ordinal);

            foreach (var card in cards)
            {
                if (!AppKey.TryDockerTarget(card.Key, out var target))
                {
                    continue;
                }

                // A stack card makes its stack present; a part card makes its stack present and answers
                // for its own service. A standalone container ('Docker:Container:<name>') is nobody's
                // split and matches neither form.
                if (target.Kind == AppKey.DockerTargetKind.Stack)
                {
                    stackCards.Add(card.Key);
                }
                else if (target.Kind == AppKey.DockerTargetKind.Part)
                {
                    partCards.Add(card.Key);
                    stackCards.Add(AppKey.DockerProject(target.Project!));
                }
            }

            List<(string StackKey, string Service)> missing = [];

            foreach (var entry in settings.AppSplits)
            {
                // An entry this build cannot read as a stack key is left alone (the settings validator
                // refuses those at boot), and so is any entry of a stack that has no card.
                if (!AppKey.TryDockerTarget(entry.Key, out var stack) ||
                    stack.Kind != AppKey.DockerTargetKind.Stack ||
                    !stackCards.Contains(entry.Key!) ||
                    entry.Services is not { Count: > 0 })
                {
                    continue;
                }

                foreach (var service in entry.Services)
                {
                    if (!partCards.Contains(AppKey.DockerPart(stack.Project!, service)))
                    {
                        missing.Add((entry.Key!, service));
                    }
                }
            }

            List<(string StackKey, string Service)> confirmed;

            lock (splitGate)
            {
                confirmed = [.. missing.Where(item => unconfirmedSplits.Contains(item))];
                unconfirmedSplits = [.. missing];
            }

            if (confirmed.Count == 0)
            {
                return;
            }

            settingsStore.RemoveStaleSplits(confirmed);

            // A settings file this app rewrote is worth naming in the log: the operator's file changed
            // without them asking, and this is the only place that says which entry and why.
            foreach (var (stackKey, service) in confirmed)
            {
                LogStaleSplitRemoved(logger, stackKey, service);
            }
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

            var (_, hiddenShortcuts) = BuildShortcutApps(observed);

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

        /// <summary>
        /// Whether a card exists under this key: one the active runtime builds, a shortcut the operator
        /// saved, or a service the dashboard discovered. The card-settings endpoints need this rather
        /// than <see cref="TryResolveAppAsync"/>: hiding or renaming a card works the same way whatever
        /// made it a card, and only the runtime ones have units to act on.
        /// </summary>
        public async Task<bool> TryResolveCardAsync(string appKey, CancellationToken cancellationToken)
        {
            if (await TryResolveAppAsync(appKey, cancellationToken).ConfigureAwait(false))
                return true;

            if (!AppKey.TrySource(appKey, out var source))
                return false;

            // The runtime sources were resolved above; only the cards the runtime does not build are
            // looked up in their own stores here.
            return source == AppSource.Shortcut
                ? shortcutStore.Load().Any(shortcut => string.Equals(AppKey.Shortcut(shortcut.Name), appKey, StringComparison.Ordinal))
                : source == AppSource.Lan && appStateStore.FindLanCard(appKey) is not null;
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

        /// <summary>
        /// The cards the active runtime does not build: the shortcuts the operator added (the settings
        /// file, because a shortcut exists because someone typed it in) and the services a LAN scan
        /// found (the state file, one per endpoint, because a discovered service exists because the
        /// dashboard saw it). Both are cards in the same grid as the runtime ones, and what the
        /// operator chooses about either one - name, icon, url, color, hidden - is the same per-card
        /// setting as any other card's ('DockerUI:Apps'), which is also applied here: for a discovered
        /// card that is the only place a choice about it can live. Their 'new' badges come from the same
        /// observation the runtime cards' badges come from.
        /// </summary>
        (IReadOnlyList<AppDto> Visible, IReadOnlyList<AppDto> Hidden) BuildShortcutApps(ObservedState? observed)
        {
            var visible = new List<AppDto>();
            var hidden = new List<AppDto>();

            foreach (var shortcut in shortcutStore.Load())
            {
                if (!Uri.TryCreate(shortcut.Url, UriKind.Absolute, out var url))
                    continue;

                var key = AppKey.Shortcut(shortcut.Name);
                var settings = settingsStore.Current?.FindApp(key);

                // A shortcut's name is its identity and its card key, so it is also what the card
                // shows unless the per-card setting says otherwise.
                AddCard(settings, AppSource.Shortcut, key, shortcut.Name, null, shortcut.Icon, url);
            }

            foreach (var card in appStateStore.LanCards)
            {
                if (card.Key is not { Length: > 0 } key || !Uri.TryCreate(card.Url, UriKind.Absolute, out var url))
                    continue;

                // A discovered card is named by the endpoint it opens - the same name the scan would
                // have given it - and what its page called itself only decorates that. The icon is
                // whatever the page served.
                var settings = settingsStore.Current?.FindApp(key);
                AddCard(settings, AppSource.Lan, key, AppKey.DefaultNameOf(key) ?? key, card.Title, card.Icon, url);
            }

            return (visible, hidden);

            void AddCard(AppUserSettings? settings, AppSource source, string key, string name, string? observedName, string? observedIcon, Uri url)
            {
                var app = new AppDto(
                    key,
                    name,
                    FirstNonEmpty(settings?.Name, observedName, name)!,
                    ResolveIcon(settings?.Icon, observedIcon),
                    AppState.Running,
                    AppCatalog.ResolveUrlOverride(key, settings, logger) ?? url,
                    [],
                    source,
                    settings?.Color ?? AppCatalog.IconHue(source, key))
                {
                    // The card's own link (the shortcut's url, the discovered endpoint) is never an
                    // override; only what 'DockerUI:Apps' says about this card is.
                    IconOverride = settings?.Icon,
                    UrlOverride = settings?.Url,
                    ColorOverride = settings?.Color,
                    IsNew = observed?.IsNewCard(key) ?? false,
                };

                (settings?.Hidden == true ? hidden : visible).Add(app);
            }
        }

        /// <summary>
        /// The icon a card shows: the operator's explicit choice (an empty string means 'no icon'),
        /// otherwise what was observed for it (a saved shortcut's icon, a LAN page's favicon).
        /// </summary>
        static string? ResolveIcon(string? overrideIcon, string? observedIcon) =>
            overrideIcon is not null
                ? (overrideIcon.Length == 0 ? null : overrideIcon)
                : string.IsNullOrWhiteSpace(observedIcon) ? null : observedIcon;

        static string? FirstNonEmpty(params string?[] values) =>
            values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        /// <summary>
        /// Makes the 'new' observation durable in the dashboard's own state file: the first app list
        /// built records every card it sees (so none of them is tagged), and every later build appends
        /// the card keys it has not seen, tagging those 'new' until the first interaction clears the
        /// flag. Every source is observed the same way - a container, a shortcut, a discovered service -
        /// because a key is what the observation is made of. Runs on every build (the monitor polls
        /// constantly), so a steady state must be a no-op, and a transient write failure must not break
        /// the app list: an unpersisted observation is simply persisted again on the next build.
        /// </summary>
        void PersistAppNewness(IEnumerable<AppDto> apps)
        {
            var keys = apps.Select(app => app.Key).ToList();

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
        /// Stamps the 'new' badge of the runtime's cards from the observed state (see
        /// <see cref="ObservedState.IsNewCard"/>). The cards the runtime does not build are stamped where
        /// they are built (<see cref="BuildShortcutApps"/>), from the same observation.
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

        [LoggerMessage(
            Level = LogLevel.Information,
            Message = "Removed the split of {StackKey}/{Service} from the settings file: the stack is deployed but reports no such service, which is what editing a compose file leaves behind.")]
        static partial void LogStaleSplitRemoved(ILogger logger, string stackKey, string service);
    }
}
