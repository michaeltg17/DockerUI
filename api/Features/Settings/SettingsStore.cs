using System.Text.Json.Nodes;
using Api.Domain;
using Api.Settings;

namespace Api.Features.Settings;

/// <summary>
/// Saves per-card overrides in the 'DockerUI:Apps' list of appsettings.json. Each entry names its
/// card by a 'Key' value (the key grammar is on <see cref="AppKey"/>): a card key cannot be the
/// JSON property name it is filed under, because the configuration system this file is bound
/// through splits property names on ':', which every card key contains. All file access goes
/// through the shared <see cref="AppSettingsStore"/>.
/// </summary>
internal sealed class SettingsStore(AppSettingsStore store)
{
    /// <summary>The current settings, bound from the configuration on every access.</summary>
    public DockerUISettings? Current => store.Current;

    /// <summary>Saves (or removes) the 'Hidden' override of the given card in the settings file.</summary>
    public void SaveAppHidden(string appKey, bool hidden)
        => store.UpdateSection(section =>
        {
            var entry = GetAppEntry(section, appKey);
            var currentlyHidden = entry[nameof(AppUserSettings.Hidden)]?.GetValue<bool>() == true;

            if (currentlyHidden == hidden)
                return false;

            // The default is false, so only the non-default value is persisted; the
            // dashboard's own project stays hidden by self-detection, not by settings.
            if (hidden)
                entry[nameof(AppUserSettings.Hidden)] = true;
            else
                entry.Remove(nameof(AppUserSettings.Hidden));

            return PruneAppEntry(section, appKey);
        });

    /// <summary>
    /// Saves the display name, icon, url and color overrides of the given card, each member asked for as
    /// a <see cref="SettingsMember{TValue}"/>: a member the request leaves out is not touched at all, a
    /// value writes it, and a member carried as null removes it — which is how a card gets back what it
    /// does not override, the name, icon, url or derived color its runtime and the dashboard resolve.
    /// An empty name or url asks for the same removal; an empty icon does not, it persists an explicit
    /// 'no icon' so the card's auto-resolved icon stays off.
    /// </summary>
    public void SaveAppSettings(
        string appKey,
        SettingsMember<string?>? displayName,
        SettingsMember<string?>? icon,
        SettingsMember<string?>? url,
        SettingsMember<int?>? color)
        => store.UpdateSection(section =>
        {
            var entry = GetAppEntry(section, appKey);
            var changed = false;

            // A name equal to the name the card would show anyway is not an override; the
            // comparison is with the key's own default name, never with the key itself.
            if (displayName is { Value: var requestedName })
            {
                var targetName = !string.IsNullOrWhiteSpace(requestedName) && !string.Equals(requestedName, AppKey.DefaultNameOf(appKey), StringComparison.Ordinal)
                    ? requestedName
                    : null;
                changed |= SetEntryValue(entry, nameof(AppUserSettings.Name), targetName);
            }

            // Null is 'no override' (the label, the images and the catalogs decide again); an empty
            // string is the operator saying 'no icon', which is a different setting.
            if (icon is { Value: var requestedIcon })
                changed |= SetEntryValue(entry, nameof(AppUserSettings.Icon), requestedIcon is null ? null : requestedIcon.Length == 0 ? string.Empty : requestedIcon);

            if (url is { Value: var requestedUrl })
                changed |= SetEntryValue(entry, nameof(AppUserSettings.Url), string.IsNullOrWhiteSpace(requestedUrl) ? null : requestedUrl);

            // A hue is stored only because a person chose it; removing the member is what gives a card
            // back the color the dashboard derives from its identity.
            if (color is { Value: var requestedHue })
                changed |= SetEntryValue(entry, nameof(AppUserSettings.Color), requestedHue);

            return changed && PruneAppEntry(section, appKey);
        });

    /// <summary>Saves the dashboard name in the 'DockerUI:Name' setting of the settings file.</summary>
    public void SaveName(string name)
        => store.UpdateSection(section =>
        {
            var target = string.Equals(name, DockerUISettings.DefaultName, StringComparison.Ordinal) ? null : name;

            if (section[nameof(DockerUISettings.Name)]?.GetValue<string>() == target)
                return false;

            if (target is null)
                section.Remove(nameof(DockerUISettings.Name));
            else
                section[nameof(DockerUISettings.Name)] = target;

            return true;
        });

    /// <summary>
    /// Renames a card's whole settings entry so a card that changes its key (a renamed manual
    /// shortcut) keeps what its operator chose about it: the display name, icon, url, color and
    /// hidden state all live in that one entry. Does nothing when the key does not change (a
    /// discovered card is keyed by its endpoint) or when the card has no entry at all.
    /// </summary>
    public void RenameAppEntry(string oldKey, string newKey)
        => store.UpdateSection(section =>
            CardEntries.MoveEntry(section, nameof(DockerUISettings.Apps), oldKey, newKey));

    /// <summary>
    /// Saves the custom display order (a list of card keys) in the 'DockerUI:Order' setting.
    /// </summary>
    public void SaveAppOrder(IReadOnlyCollection<string> order)
        => store.UpdateSection(section =>
        {
            var current = section[nameof(DockerUISettings.Order)] as JsonArray;

            if (order.Count == 0)
            {
                if (current is null)
                    return false;
                section.Remove(nameof(DockerUISettings.Order));
                return true;
            }

            if (current is not null &&
                current.Select(node => node?.GetValue<string>()).SequenceEqual(order))
                return false;

            section[nameof(DockerUISettings.Order)] = new JsonArray([.. order.Select(key => (JsonNode)key)]);
            return true;
        });

    /// <summary>
    /// Renames an entry in the custom display order so a card that changes its key (a
    /// renamed manual shortcut) keeps its position. Does nothing when there is no custom
    /// order, or when the key does not change (a discovered card is keyed by its endpoint).
    /// </summary>
    public void RenameInAppOrder(string oldKey, string newKey)
        => store.UpdateSection(section =>
        {
            if (string.Equals(oldKey, newKey, StringComparison.Ordinal))
                return false;

            if (section[nameof(DockerUISettings.Order)] is not JsonArray order)
                return false;

            var changed = false;
            for (var i = 0; i < order.Count; i++)
            {
                if (order[i]?.GetValue<string>() is { } entry &&
                    string.Equals(entry, oldKey, StringComparison.Ordinal))
                {
                    order[i] = newKey;
                    changed = true;
                }
            }

            return changed;
        });

    /// <summary>
    /// Saves the services split out of the stack a card key names in the 'DockerUI:AppSplits'
    /// list. An empty list removes that stack's entry; when no entries remain, the whole
    /// section is dropped.
    /// </summary>
    public void SaveAppSplits(string stackKey, IReadOnlyCollection<string> services)
        => store.UpdateSection(section =>
        {
            var splits = section[nameof(DockerUISettings.AppSplits)] as JsonArray;
            var existing = IndexOfEntry(splits, nameof(AppSplitSettings.Key), stackKey);

            if (services.Count == 0)
            {
                if (existing < 0)
                    return false;

                splits!.RemoveAt(existing);

                if (splits.Count == 0)
                    section.Remove(nameof(DockerUISettings.AppSplits));

                return true;
            }

            var current = existing < 0
                ? null
                : (splits![existing] as JsonObject)?[nameof(AppSplitSettings.Services)] as JsonArray;

            if (current is not null &&
                current.Select(node => node?.GetValue<string>()).SequenceEqual(services, StringComparer.Ordinal))
                return false;

            splits ??= [];
            section[nameof(DockerUISettings.AppSplits)] = splits;

            // The entry is replaced rather than edited: a list is only ever written whole, and a
            // stale 'Services' member next to a new one would outlive the split it described.
            if (existing >= 0)
                splits.RemoveAt(existing);

            splits.Add(new JsonObject
            {
                [nameof(AppSplitSettings.Key)] = stackKey,
                [nameof(AppSplitSettings.Services)] = new JsonArray([.. services.Select(service => (JsonNode)service)]),
            });

            return true;
        });

    /// <summary>
    /// Removes the named services from the 'DockerUI:AppSplits' list, and with it any entry that has
    /// nothing left to say - which is the same result as joining its last part by hand. Whether a service
    /// is stale is not this method's judgement: the caller decides it from the cards the dashboard just
    /// built, and only says so after seeing it twice (<see cref="Apps.AppService.PruneStaleSplits"/>).
    /// A steady state writes nothing, because a list that names none of these services is left untouched.
    /// </summary>
    public void RemoveStaleSplits(IReadOnlyCollection<(string StackKey, string Service)> staleServices)
        => store.UpdateSection(section =>
        {
            if (section[nameof(DockerUISettings.AppSplits)] is not JsonArray splits)
            {
                return false;
            }

            var byStack = staleServices
                .GroupBy(item => item.StackKey, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Select(item => item.Service).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
            var changed = false;

            // Walked backwards because entries are removed while walking them.
            for (var index = splits.Count - 1; index >= 0; index--)
            {
                if (splits[index] is not JsonObject entry ||
                    entry[nameof(AppSplitSettings.Key)] is not JsonValue keyNode ||
                    !keyNode.TryGetValue(out string? stackKey) ||
                    !byStack.TryGetValue(stackKey, out var stale))
                {
                    continue;
                }

                // An entry that lists no services has nothing here to remove (the split endpoint writes
                // an empty list as no entry at all), so it is left as it stands.
                if (entry[nameof(AppSplitSettings.Services)] is not JsonArray listed)
                {
                    continue;
                }

                var kept = new List<string>();

                foreach (var item in listed)
                {
                    if (item is JsonValue value &&
                        value.TryGetValue(out string? service) &&
                        !stale.Contains(service))
                    {
                        kept.Add(service);
                    }
                }

                if (kept.Count == listed.Count)
                {
                    continue;
                }

                // Nothing left to say is the same answer as joining the last part: the entry goes.
                if (kept.Count == 0)
                {
                    splits.RemoveAt(index);
                }
                else
                {
                    entry[nameof(AppSplitSettings.Services)] = new JsonArray([.. kept.Select(service => (JsonNode)service)]);
                }

                changed = true;
            }

            if (splits.Count == 0)
            {
                section.Remove(nameof(DockerUISettings.AppSplits));
            }

            return changed;
        });

    /// <summary>Saves the subnet a LAN scan used in the 'DockerUI:Lan:Subnet' setting.</summary>
    public void SaveLanSubnet(string subnet)
        => store.UpdateSection(section =>
        {
            var lan = section[nameof(DockerUISettings.Lan)] as JsonObject ?? [];
            section[nameof(DockerUISettings.Lan)] = lan;

            if (lan[nameof(LanSettings.Subnet)]?.GetValue<string>() == subnet)
                return false;

            lan[nameof(LanSettings.Subnet)] = subnet;
            return true;
        });

    /// <summary>
    /// The list entry holding the overrides of one card, created (with its <c>Key</c> member) when
    /// the card has no entry yet.
    /// </summary>
    static JsonObject GetAppEntry(JsonObject section, string appKey) =>
        CardEntries.Entry(section, nameof(DockerUISettings.Apps), appKey);

    /// <summary>
    /// Drops the card's entry once no override is left in it; the section itself stays, like any
    /// other section the dashboard owns. The 'Key' member does not count as an override: an entry
    /// holding nothing else describes no setting.
    /// </summary>
    static bool PruneAppEntry(JsonObject section, string appKey) =>
        CardEntries.Prune(section, nameof(DockerUISettings.Apps), appKey);

    /// <summary>
    /// The index of the entry that names this card in one of the per-card lists, or -1 when there
    /// is none. A card is named by a member holding its card key, never by a JSON property name:
    /// the configuration system that reads this file splits property names on ':', which every card
    /// key contains, so a key written as a name would arrive split in half.
    /// </summary>
    static int IndexOfEntry(JsonArray? entries, string keyMember, string key) =>
        keyMember == CardEntries.KeyMember
            ? CardEntries.IndexOf(entries, key)
            : IndexOfNamedEntry(entries, keyMember, key);

    static int IndexOfNamedEntry(JsonArray? entries, string keyMember, string key)
    {
        if (entries is null)
            return -1;

        for (var index = 0; index < entries.Count; index++)
        {
            if (entries[index] is JsonObject entry &&
                entry[keyMember] is JsonValue value &&
                value.TryGetValue(out string? entryKey) &&
                string.Equals(entryKey, key, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>
    /// Applies one member of a card's entry: a null target removes it (no override), a value
    /// replaces it. Reports whether the entry actually changed, so a save that repeats the current
    /// state never rewrites the settings file.
    /// </summary>
    static bool SetEntryValue(JsonObject entry, string member, string? target) =>
        CardEntries.SetValue(entry, member, target);

    /// <summary>
    /// The same for a member that holds a number: the settings file keeps it as a number, the way a
    /// person editing the file would write it.
    /// </summary>
    static bool SetEntryValue(JsonObject entry, string member, int? target) =>
        CardEntries.SetValue(entry, member, target);
}
