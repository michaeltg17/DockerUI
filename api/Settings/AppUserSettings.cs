namespace Api.Settings
{
    /// <summary>
    /// User overrides for one card, one entry of the 'DockerUI:Apps' list. The key grammar is on
    /// <see cref="Api.Domain.AppKey"/>.
    /// </summary>
    /// <remarks>
    /// The card's key is a <em>value</em> of this entry, not the JSON property name it is filed
    /// under. It cannot be a property name: these settings are bound through the .NET configuration
    /// system, whose path separator is ':' - the separator every card key contains - so an object
    /// key like 'Docker:web-stack' would arrive split into a nested section instead of one key.
    /// </remarks>
#pragma warning disable CA1056 // URL-like members stay strings so one bad value degrades gracefully instead of invalidating the whole settings
    internal sealed record AppUserSettings
    {
        /// <summary>
        /// Which card this entry describes: its card key. A value, never a property name (see the
        /// remarks); the settings validator rejects an entry whose key is missing or is only an app name.
        /// </summary>
        public string? Key { get; set; }

        /// <summary>Display name shown on the card (wins over the compose project name).</summary>
        public string? Name { get; set; }

        /// <summary>Full URL the app should open with (wins over port-based resolution).</summary>
        public string? Url { get; set; }

        /// <summary>
        /// Icon path or URL (wins over the 'dockerui.icon' label and the built-in catalog).
        /// An explicit empty string means the user chose no icon; an absent value lets the
        /// app fall back to its resolved icon.
        /// </summary>
        public string? Icon { get; set; }

        /// <summary>Hide the app from the dashboard.</summary>
        public bool Hidden { get; set; }

        /// <summary>
        /// Icon hue override (0–359) for this card. The app never writes it: a card's default hue
        /// is derived from its source and card key (AppCatalog.IconHue), so only a value set by the
        /// user belongs here, and a card whose stack is removed and recreated keeps its color
        /// without anything being stored.
        /// </summary>
        public int? Color { get; set; }

        /// <summary>
        /// Whether the app is still tagged 'new': detected after the dashboard's first
        /// observation and not yet interacted with. Managed by the app list and cleared by
        /// the first interaction; defaults to false.
        /// </summary>
        public bool New { get; set; }

        /// <summary>
        /// The replica count a kubernetes workload had before it was last stopped, so
        /// 'Start' can bring it back at the same size (Kubernetes forgets the count when a
        /// workload is scaled to zero). Managed by the kubernetes backend, not by the user;
        /// always null for docker apps.
        /// </summary>
        public int? LastReplicas { get; set; }

        /// <summary>
        /// The spec (json) the kubernetes backend snapshotted when it first saw a standalone
        /// pod: a pod has no controller to recreate it, so 'Start' and 'Restart' restore it
        /// from this snapshot. Managed by the kubernetes backend, not by the user; always
        /// null for docker apps and kubernetes workloads.
        /// </summary>
        public string? PodSpec { get; set; }
    }
#pragma warning restore CA1056
}
