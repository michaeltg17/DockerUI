using System.Text.Json.Nodes;

namespace DockerUI.Api.Settings;

/// <summary>
/// The per-card lists both persisted files use: <c>Apps</c> in <c>appsettings.json</c> (what the
/// operator wants, <see cref="AppUserSettings"/>) and <c>Apps</c> plus <c>LanCards</c> in
/// <c>appstate.json</c> (what the dashboard observed, <see cref="ObservedCard"/> and
/// <see cref="ObservedLanCard"/>). The shape is the same in all of them - a list whose entries name
/// their card in a <c>Key</c> value - and so is the reason: a card key contains ':', the
/// separator the configuration system splits JSON property names on, so a key can never be the property
/// name an entry is filed under. Keeping the traversal in one place is what stops the files drifting
/// apart in the one detail a person has to get right when they edit any of them by hand.
/// </summary>
internal static class CardEntries
{
    /// <summary>The member that names the card an entry describes.</summary>
    public const string KeyMember = "Key";

    /// <summary>
    /// The per-card list under a section, created when the section has none yet.
    /// </summary>
    public static JsonArray List(JsonObject root, string sectionName)
    {
        if (root[sectionName] is JsonArray existing)
            return existing;

        var created = new JsonArray();
        root[sectionName] = created;
        return created;
    }

    /// <summary>
    /// The entry describing one card, created (with its <c>Key</c> member) when the card has none.
    /// </summary>
    public static JsonObject Entry(JsonObject root, string sectionName, string cardKey)
    {
        var entries = List(root, sectionName);
        var index = IndexOf(entries, cardKey);

        if (index >= 0 && entries[index] is JsonObject existing)
            return existing;

        var entry = new JsonObject { [KeyMember] = cardKey };
        entries.Add(entry);

        return entry;
    }

    /// <summary>
    /// Drops the card's entry once nothing is left in it, and reports <c>true</c> so a caller can
    /// return it as its "the file changed" answer: an entry that holds only its key describes nothing,
    /// and the section itself stays, like any other section the dashboard owns.
    /// </summary>
    public static bool Prune(JsonObject root, string sectionName, string cardKey)
    {
        var entries = List(root, sectionName);
        var index = IndexOf(entries, cardKey);

        if (index >= 0 &&
            entries[index] is JsonObject entry &&
            !entry.Any(pair => !string.Equals(pair.Key, KeyMember, StringComparison.Ordinal)))
        {
            entries.RemoveAt(index);
        }

        return true;
    }

    /// <summary>
    /// Drops the card's entry outright - for a card that no longer exists at all, as opposed to
    /// <see cref="Prune"/>, which drops an entry only once it says nothing.
    /// </summary>
    public static bool Remove(JsonObject root, string sectionName, string cardKey)
    {
        if (root[sectionName] is not JsonArray entries)
            return false;

        var index = IndexOf(entries, cardKey);

        if (index < 0)
            return false;

        entries.RemoveAt(index);
        return true;
    }

    /// <summary>
    /// The index of the entry that names this card, or -1 when there is none. Comparison is
    /// ordinal: the runtime produced the key that was written, so a case difference is a different
    /// card, not a spelling of the same one.
    /// </summary>
    public static int IndexOf(JsonArray? entries, string cardKey)
    {
        if (entries is null)
            return -1;

        for (var index = 0; index < entries.Count; index++)
        {
            if (entries[index] is JsonObject entry &&
                entry[KeyMember] is JsonValue value &&
                value.TryGetValue(out string? entryKey) &&
                string.Equals(entryKey, cardKey, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>
    /// Whether the list holds an entry for this card.
    /// </summary>
    public static bool Has(JsonArray? entries, string cardKey) => IndexOf(entries, cardKey) >= 0;

    /// <summary>
    /// Applies one member of an entry: a null target removes it, a value replaces it. Reports whether
    /// the entry actually changed, so a write that repeats what is already stored never rewrites the
    /// file — the dashboard asks on every poll, and a steady state must be silent.
    /// </summary>
    public static bool SetValue(JsonObject entry, string member, string? target)
    {
        var current = entry[member];

        var unchanged = current is null
            ? target is null
            : target is not null && current is JsonValue value && value.TryGetValue(out string? text)
                && string.Equals(text, target, StringComparison.Ordinal);

        if (unchanged)
            return false;

        if (target is null)
            entry.Remove(member);
        else
            entry[member] = target;

        return true;
    }

    /// <summary>
    /// Applies a numeric member — the same three cases as the text one, because a color is a number
    /// and the answer a person gives about it is the same shape: leave the member out, give it a value,
    /// or set it to null. The value is written as a number, which is what a hand edit would write.
    /// </summary>
    public static bool SetValue(JsonObject entry, string member, int? target)
    {
        var current = entry[member];

        var unchanged = current is null
            ? target is null
            : target is not null && current is JsonValue value && value.TryGetValue(out int stored)
                && stored == target;

        if (unchanged)
            return false;

        if (target is null)
            entry.Remove(member);
        else
            entry[member] = target.Value;

        return true;
    }

    /// <summary>
    /// Moves one card's entry to a new card key. What a person chose about a card belongs to the card,
    /// not to the key it happened to be filed under first, so a card whose key changes (a renamed
    /// shortcut) keeps its name, icon, url, color and hidden state. An entry already filed under the
    /// new key is dropped: it describes nothing that lives there now, while this one describes the card
    /// that does.
    /// </summary>
    public static bool MoveEntry(JsonObject root, string sectionName, string fromKey, string toKey)
    {
        if (string.Equals(fromKey, toKey, StringComparison.Ordinal))
            return false;

        if (root[sectionName] is not JsonArray entries)
            return false;

        var index = IndexOf(entries, fromKey);

        if (index < 0)
            return false;

        var entry = (JsonObject)entries[index]!;

        var existing = IndexOf(entries, toKey);

        if (existing >= 0)
            entries.RemoveAt(existing);

        entry[KeyMember] = toKey;
        return true;
    }
}
