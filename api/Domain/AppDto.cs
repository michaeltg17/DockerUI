namespace Api.Domain
{
    internal enum AppState
    {
        Running,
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
        // hue AppCatalog.IconHue derives from the card's source and key. Never null and never
        // stored: the same card always gets the same hue.
        int Color,
        // Whether the docker app is still tagged 'new': detected after the dashboard's
        // first observation and not yet interacted with (persisted in the settings).
        // Always false for shortcuts and lan apps.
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
    }

    internal sealed record AppServiceDto(
        string Name,
        string ContainerId,
        string? Image,
        bool IsRunning);
}
