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
    /// Saves the display name, icon, and url overrides of the given card. A member the body leaves
    /// out is not touched at all; an empty one is an explicit instruction: an empty name or url
    /// clears the override so the card falls back to its runtime name/url, while an empty icon
    /// persists an explicit 'no icon', so the card's auto-resolved icon stays off.
    /// </summary>
    public void SaveAppSettings(string appKey, string? displayName, string? icon, string? url)
        => store.UpdateSection(section =>
        {
            var entry = GetAppEntry(section, appKey);
            var changed = false;

            // A name equal to the name the card would show anyway is not an override; the
            // comparison is with the key's own default name, never with the key itself.
            if (displayName is not null)
            {
                var targetName = !string.IsNullOrWhiteSpace(displayName) && !string.Equals(displayName, AppKey.DefaultNameOf(appKey), StringComparison.Ordinal)
                    ? displayName
                    : null;
                changed |= SetEntryValue(entry, nameof(AppUserSettings.Name), targetName);
            }

            if (icon is not null)
                changed |= SetEntryValue(entry, nameof(AppUserSettings.Icon), string.IsNullOrWhiteSpace(icon) ? string.Empty : icon);

            if (url is not null)
                changed |= SetEntryValue(entry, nameof(AppUserSettings.Url), string.IsNullOrWhiteSpace(url) ? null : url);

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
    /// Updates the observed-apps baseline ('DockerUI:KnownApps') with the card keys the app
    /// list just built: the first observation writes the whole baseline without tagging
    /// anything, and a later observation appends the keys it has not seen before and flags
    /// them 'new' until the first interaction clears the flag. Does nothing when every key
    /// is already observed, so a steady state never rewrites the settings file.
    /// </summary>
    public void SaveAppNewness(IReadOnlyCollection<string> appKeys)
        => store.UpdateSection(section =>
        {
            if (section[nameof(DockerUISettings.KnownApps)] is not JsonArray knownApps)
            {
                // The first observation is the baseline: everything observed now was
                // already there, so nothing is tagged.
                section[nameof(DockerUISettings.KnownApps)] = new JsonArray([.. appKeys.Select(key => (JsonNode)key)]);
                return true;
            }

            var newKeys = appKeys
                .Where(key => !knownApps.Select(node => node?.GetValue<string>()).Contains(key, StringComparer.Ordinal))
                .ToList();

            if (newKeys.Count == 0)
                return false;

            foreach (var key in newKeys)
            {
                knownApps.Add((JsonNode)key);
                GetAppEntry(section, key)[nameof(AppUserSettings.New)] = true;
            }

            return true;
        });

    /// <summary>
    /// Clears the 'new' flag of the given card once the user interacts with it. The
    /// flag defaults to false, so only the non-default value is persisted and the key is
    /// removed again (with the app entry when it becomes empty).
    /// </summary>
    public void SaveAppSeen(string appKey)
        => store.UpdateSection(section =>
        {
            if (section[nameof(DockerUISettings.Apps)] is not JsonArray apps)
                return false;

            var index = IndexOfEntry(apps, nameof(AppUserSettings.Key), appKey);

            if (index < 0 || apps[index] as JsonObject is not { } entry)
                return false;

            if (entry[nameof(AppUserSettings.New)]?.GetValue<bool>() != true)
                return false;

            entry.Remove(nameof(AppUserSettings.New));
            return PruneAppEntry(section, appKey);
        });

    /// <summary>
    /// Saves the replica count the kubernetes backend remembers for a stopped workload, so
    /// 'Start' can bring the workload back at its previous size. Null removes the override
    /// (the workload had no scale of its own, e.g. a DaemonSet).
    /// </summary>
    public void SaveAppLastReplicas(string appKey, int? replicas)
        => store.UpdateSection(section =>
        {
            var entry = GetAppEntry(section, appKey);
            var current = entry[nameof(AppUserSettings.LastReplicas)]?.GetValue<int?>();

            if (current == replicas)
                return false;

            if (replicas is null)
                entry.Remove(nameof(AppUserSettings.LastReplicas));
            else
                entry[nameof(AppUserSettings.LastReplicas)] = replicas.Value;

            return PruneAppEntry(section, appKey);
        });

    /// <summary>
    /// Saves the pod spec snapshot the kubernetes backend takes of a standalone pod (json),
    /// so the pod can be recreated after a stop. An empty spec removes the snapshot.
    /// </summary>
    public void SaveAppPodSpec(string appKey, string? spec)
        => store.UpdateSection(section =>
        {
            var entry = GetAppEntry(section, appKey);
            var current = entry[nameof(AppUserSettings.PodSpec)]?.GetValue<string>();

            if (current == spec)
                return false;

            if (string.IsNullOrEmpty(spec))
                entry.Remove(nameof(AppUserSettings.PodSpec));
            else
                entry[nameof(AppUserSettings.PodSpec)] = spec;

            return PruneAppEntry(section, appKey);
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
    static JsonArray GetAppsSection(JsonObject section) =>
        section[nameof(DockerUISettings.Apps)] as JsonArray ?? CreateAppsSection(section);

    static JsonArray CreateAppsSection(JsonObject section)
    {
        var apps = new JsonArray();
        section[nameof(DockerUISettings.Apps)] = apps;
        return apps;
    }

    static JsonObject GetAppEntry(JsonObject section, string appKey)
    {
        var apps = GetAppsSection(section);
        var index = IndexOfEntry(apps, nameof(AppUserSettings.Key), appKey);

        if (index >= 0 && apps[index] is JsonObject existing)
            return existing;

        var entry = new JsonObject { [nameof(AppUserSettings.Key)] = appKey };
        apps.Add(entry);

        return entry;
    }

    /// <summary>
    /// Drops the card's entry once no override is left in it; the section itself stays, like any
    /// other section the dashboard owns. The 'Key' member does not count as an override: an entry
    /// holding nothing else describes no setting.
    /// </summary>
    static bool PruneAppEntry(JsonObject section, string appKey)
    {
        var apps = GetAppsSection(section);
        var index = IndexOfEntry(apps, nameof(AppUserSettings.Key), appKey);

        if (index >= 0 &&
            apps[index] is JsonObject entry &&
            !entry.Any(pair => !string.Equals(pair.Key, nameof(AppUserSettings.Key), StringComparison.Ordinal)))
        {
            apps.RemoveAt(index);
        }

        return true;
    }

    /// <summary>
    /// The index of the entry that names this card in one of the per-card lists, or -1 when there
    /// is none. A card is named by a member holding its card key, never by a JSON property name:
    /// the configuration system that reads this file splits property names on ':', which every card
    /// key contains, so a key written as a name would arrive split in half.
    /// </summary>
    static int IndexOfEntry(JsonArray? entries, string keyMember, string key)
    {
        if (entries is null)
            return -1;

        for (var index = 0; index < entries.Count; index++)
        {
            if (entries[index] is JsonObject entry &&
                entry[keyMember] is JsonValue value &&
                value.TryGetValue(out string? entryKey) &&
                string.Equals(entryKey, key, StringComparison.Ordinal))
                return index;
        }

        return -1;
    }

    /// <summary>
    /// Applies one member of a card's entry: a null target removes it (no override), a value
    /// replaces it. Reports whether the entry actually changed, so a save that repeats the current
    /// state never rewrites the settings file.
    /// </summary>
    static bool SetEntryValue(JsonObject entry, string member, string? target)
    {
        if (string.Equals(entry[member]?.GetValue<string>(), target, StringComparison.Ordinal))
            return false;

        if (target is null)
            entry.Remove(member);
        else
            entry[member] = target;

        return true;
    }
}
