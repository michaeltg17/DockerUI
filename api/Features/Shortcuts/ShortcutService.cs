using DockerUI.Api.Features.Apps;
using DockerUI.Api.Features.Apps.Background;
using DockerUI.Api.Features.Apps.Endpoints;
using DockerUI.Api.Features.Apps.Hubs;
using DockerUI.Api.Features.Settings;
using DockerUI.Api.Exceptions;
using DockerUI.Api.Settings;
using Microsoft.AspNetCore.SignalR;
using DockerUI.Api.Domain;

namespace DockerUI.Api.Features.Shortcuts
{
    /// <summary>
    /// Shared shortcut operations: input validation, persistence via <see cref="ShortcutStore"/>,
    /// and the broadcast to connected clients after every change.
    /// </summary>
    internal sealed class ShortcutService(
        ShortcutStore store,
        SettingsStore settingsStore,
        AppService appService,
        IHubContext<AppAppsHub> hub,
        IAppStateMonitor monitor)
    {
        public IReadOnlyList<Shortcut> GetAll() => store.Load();

        public async Task<IReadOnlyList<Shortcut>> CreateAsync(Shortcut input, int? color, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(input);
            var name = ValidateName(input.Name);
            var url = ValidateUrl(input.Url);
            var hue = ValidateHue(color);
            var shortcuts = store.Load().ToList();

            if (shortcuts.Any(shortcut => string.Equals(shortcut.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new ConflictException($"A shortcut named '{name}' already exists.");

            shortcuts.Add(new Shortcut(name, url, NormalizeIcon(input.Icon)));

            // The card this link becomes only exists once the link is saved, which is why its color is
            // written here and not by the card-settings verb: that one addresses a card by its key. The
            // broadcast comes after both writes, so the new card appears already wearing what was chosen.
            store.Save(shortcuts);

            if (hue is { } chosenHue)
                settingsStore.SaveAppSettings(AppKey.Shortcut(name), null, null, null, new SettingsMember<int?>(chosenHue));

            await AppsEndpointsBroadcast.BroadcastAsync(appService, hub, monitor, cancellationToken).ConfigureAwait(false);
            return shortcuts;
        }

        public async Task<IReadOnlyList<Shortcut>> UpdateAsync(string name, Shortcut input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(input);
            var newName = ValidateName(input.Name);
            var url = ValidateUrl(input.Url);
            var shortcuts = store.Load().ToList();
            var index = FindIndex(shortcuts, name);

            if (index < 0)
                throw new ShortcutNotFoundException(name);

            // Renaming onto another shortcut's name would make name lookups ambiguous.
            if (shortcuts
                    .Where((shortcut, position) => position != index)
                    .Any(shortcut => string.Equals(shortcut.Name, newName, StringComparison.OrdinalIgnoreCase)))
                throw new ConflictException($"A shortcut named '{newName}' already exists.");

            // A shortcut's card key is its name, so a rename is a new card: everything the operator
            // chose about the old key - hidden, name, icon, url, color - moves to the new one, and the
            // card keeps its place in the order. The record itself only carries the link.
            var oldKey = AppKey.Shortcut(shortcuts[index].Name);
            var newKey = AppKey.Shortcut(newName);

            shortcuts[index] = shortcuts[index] with
            {
                Name = newName,
                Url = url,
                Icon = NormalizeIcon(input.Icon),
            };

            if (!string.Equals(name, newName, StringComparison.Ordinal))
            {
                settingsStore.RenameAppEntry(oldKey, newKey);
                settingsStore.RenameInAppOrder(oldKey, newKey);
            }

            return await SaveAndBroadcastAsync(shortcuts, cancellationToken).ConfigureAwait(false);
        }

        public async Task DeleteAsync(string name, CancellationToken cancellationToken)
        {
            var shortcuts = store.Load().ToList();
            var index = FindIndex(shortcuts, name);

            if (index < 0)
                throw new ShortcutNotFoundException(name);

            shortcuts.RemoveAt(index);
            await SaveAndBroadcastAsync(shortcuts, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Persists the given (already validated) shortcut list and broadcasts. The LAN scan uses
        /// this to add many shortcuts and apply enrichment in a single write.
        /// </summary>
        public async Task<IReadOnlyList<Shortcut>> SaveManyAsync(List<Shortcut> shortcuts, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(shortcuts);
            return await SaveAndBroadcastAsync(shortcuts, cancellationToken).ConfigureAwait(false);
        }

        static int FindIndex(List<Shortcut> shortcuts, string name) =>
            shortcuts.FindIndex(shortcut => string.Equals(shortcut.Name, name, StringComparison.OrdinalIgnoreCase));

        async Task<IReadOnlyList<Shortcut>> SaveAndBroadcastAsync(List<Shortcut> shortcuts, CancellationToken cancellationToken)
        {
            store.Save(shortcuts);
            await AppsEndpointsBroadcast.BroadcastAsync(appService, hub, monitor, cancellationToken).ConfigureAwait(false);
            return shortcuts;
        }

        static string ValidateName(string? name)
        {
            var trimmed = name?.Trim();

            return string.IsNullOrWhiteSpace(trimmed)
                ? throw new BadHttpRequestException("The shortcut name is required.")
                : trimmed;
        }

        // The rule is not this feature's own: a shortcut and a card's url override are held to the
        // same grammar, because the two of them may open one address. The original (trimmed) url is
        // stored, not the parsed Uri: Uri.ToString() normalizes (e.g. appends '/' to
        // 'obs://startstream'), which changes the exact string a browser protocol handler receives.
        // The UI already https-prefixes scheme-less values, so the stored url is always absolute.
        const string UrlSubject = "shortcut";

        static string ValidateUrl(string? url) => AbsoluteUrl.Validate(url, UrlSubject);

        // A hue is a whole number of degrees, and the bound is the one the setting defines: a request
        // that names a color is held to what a hand-written settings file is held to at boot.
        static int? ValidateHue(int? hue) =>
            hue is null or (>= 0 and <= AppUserSettings.MaxIconHue)
                ? hue
                : throw new BadHttpRequestException($"The shortcut color must be a hue between 0 and {AppUserSettings.MaxIconHue} degrees, or null.");

        static string? NormalizeIcon(string? icon) => string.IsNullOrWhiteSpace(icon) ? null : icon;
    }
}
