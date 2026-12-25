namespace DockerUI.Api.Settings
{
    /// <summary>
    /// Reads the per-card settings sections. They are lists whose entries name their card
    /// (see <see cref="AppUserSettings.Key"/>), so looking a card up means finding its entry -
    /// the lists are short, and a linear scan is the whole cost.
    /// </summary>
    internal static class DockerUISettingsExtensions
    {
        /// <summary>
        /// The settings entry for the card a key names, or null when the card has no overrides.
        /// The first entry wins if a hand-edited file repeats a card; the settings validator
        /// rejects that case at boot.
        /// </summary>
        public static AppUserSettings? FindApp(this DockerUISettings? settings, string appKey) =>
            settings?.Apps is { } apps
                ? apps.FirstOrDefault(entry => KeyEquals(entry.Key, appKey))
                : null;

        /// <summary>
        /// The services a stack has split out into cards of their own, as the settings list them
        /// (empty when the stack has none). Callers that act on the names filter and dedupe them.
        /// </summary>
        public static IReadOnlyCollection<string> FindSplitServices(this DockerUISettings? settings, string stackKey) =>
            settings?.AppSplits is { } splits
                ? splits.FirstOrDefault(entry => KeyEquals(entry.Key, stackKey))?.Services ?? []
                : [];

        static bool KeyEquals(string? entryKey, string key) => string.Equals(entryKey, key, StringComparison.Ordinal);
    }
}
