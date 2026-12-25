namespace DockerUI.Api.Settings
{
    /// <summary>
    /// User overrides for one card, one entry of the 'DockerUI:Apps' list. The key grammar is on
    /// <see cref="DockerUI.Api.Domain.AppKey"/>.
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
        /// The highest valid icon hue: hues are whole degrees of the 360-degree color wheel. This is
        /// the bound next to the setting it bounds, so the settings validator and the verb that saves
        /// a card's color read the same number.
        /// </summary>
        public const int MaxIconHue = 359;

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
        /// The hue (0–<see cref="MaxIconHue"/>) this card shows. It is here only when a person chose
        /// it - by hand in this file or in a card's dialog. The app never writes one: every default
        /// comes from <c>AppCatalog.IconHue</c>, so a settings file without a Color and every card
        /// nobody touched still reproduce their colors in a fresh process.
        /// </summary>
        public int? Color { get; set; }

        // Nothing below this line: what the dashboard *observed* about a card — the 'new' flag, a
        // kubernetes workload's previous replica count, a standalone pod's spec — is in
        // DockerUI.Api.Settings.ObservedState, written to appstate.json. This record is the operator's side of a
        // card; a member belongs here only when a person wrote it because they wanted something.
    }
#pragma warning restore CA1056
}
