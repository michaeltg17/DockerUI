namespace DockerUI.Api.Domain
{
    /// <summary>
    /// The state a card shows: the roll-up of its units as the runtime reports them in this
    /// reading. Nothing here is remembered between two readings and nothing here records that the
    /// dashboard was asked to do something - there is no in-flight flag anywhere in the app.
    /// </summary>
    internal enum AppState
    {
        Running,

        /// <summary>
        /// The runtime says this card is in the middle of being brought up: one of its units is
        /// not ready yet and the runtime itself says so about that unit (the daemon's
        /// <c>(health: starting)</c>, a pod that is Pending or being deleted). A card that is
        /// only partly up is in motion too - that is what a roll-out looks like from outside it -
        /// and the unit list on the same response is what says how far it has got.
        /// A docker stop is deliberately not one of these: measured on Docker 29.10, a container
        /// inside its stop grace keeps reporting <c>running</c>/<c>Up N seconds</c> with no marker
        /// of any kind until the daemon kills it, so no reading can tell a stopping app from a
        /// running one. Only the client that asked knows that.
        /// </summary>
        Transitioning,

        Stopped
    }

    /// <summary>Where an app comes from: a docker stack/container, a kubernetes workload/pod, a manual shortcut, or a LAN-scanned service.</summary>
    internal enum AppSource
    {
        Docker,
        Kubernetes,
        Shortcut,
        Lan
    }

    /// <summary>
    /// A docker compose stack (or standalone container), a kubernetes workload (or
    /// standalone pod), a manual shortcut, or a LAN-scanned service, as shown in the UI.
    /// </summary>
    internal sealed record AppDto(
        // The card's qualified identity (see AppKey): what the API routes, the hub, and every
        // per-app setting address it by, and the only member guaranteed unique across the
        // grid. Never shown to a user.
        string Key,
        // The name the runtime knows it by (the compose project, the split-out service, the
        // container, the workload or pod, the shortcut). Presentation and search only — never
        // a lookup key: two cards may share one, which is exactly what the key exists to allow.
        string Name,
        string DisplayName,
        string? Icon,
        AppState State,
        Uri? Url,
        IReadOnlyList<AppServiceDto> Services,
        AppSource Source,
        // The icon hue (0-359) for the card. Always resolved before an app reaches the wire:
        // the user's 'DockerUI:Apps.<key>.Color' override when there is one, otherwise the
        // hue AppCatalog.IconHue derives from the card's source and key. The app never decides
        // a hue on its own, so nothing it derives is stored: the same card gets the same hue
        // in a fresh process with an empty settings file.
        int Color,
        // Whether the card is still tagged 'new': it appeared after the dashboard's first
        // observation and has not been interacted with yet (the flag is in the state file).
        // Every source is observed the same way, so a shortcut that was just added and a service
        // a scan just found are tagged like a stack that was just deployed.
        bool IsNew = false,
        // The human-readable problem the app is in (crashed, crash-looping, unhealthy, ...),
        // or null when healthy. Always null for shortcuts and lan apps.
        string? Problem = null,
        // The key of the stack a split part was split out of; null for regular apps and shortcuts.
        string? SplitFrom = null)
    {
        /// <summary>
        /// The services split out of this stack (its Split submenu shows them checked);
        /// empty when none.
        /// </summary>
        public string[] SplitServices { get; init; } = [];

        /// <summary>
        /// What this card's operator set for its icon, spelled exactly as the settings file holds it —
        /// absent (null) is no override and the label, the images and the catalogs decide, an empty
        /// string is an explicit 'no icon', a path is that icon. The dialog needs this because
        /// <c>Icon</c> above is the resolved result: prefilling a form from it would turn every save
        /// into an override the operator never chose.
        /// </summary>
        public string? IconOverride { get; init; }

        /// <summary>
        /// The url this card's operator set, or null when none is set and the url above is what the
        /// runtime resolves (a published port, a shortcut's own link, a discovered endpoint).
        /// </summary>
        public string? UrlOverride { get; init; }

        /// <summary>
        /// The hue this card's operator chose for it, or null when none is set and the color above is
        /// the hue the dashboard derives from the card's identity. Same reason as the two above: the
        /// dialog has to start from what was set, and a form prefilled from the resolved hue would
        /// write a color nobody chose on its first ordinary save.
        /// </summary>
        public int? ColorOverride { get; init; }
    }

    internal sealed record AppServiceDto(
        string Name,
        string ContainerId,
        string? Image,
        bool IsRunning);
}
