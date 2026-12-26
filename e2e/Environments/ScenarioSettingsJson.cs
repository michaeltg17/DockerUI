using System.Text.Json;

namespace E2E.Environments;

/// <summary>
/// Reads the per-card sections of a scenario's appsettings.json the way the dashboard writes them:
/// 'Apps' and 'AppSplits' are lists whose entries carry the card key in a 'Key' member. A card key
/// can never be the JSON property name an entry is filed under, because the configuration system the
/// dashboard binds this file through splits property names on ':' - the separator every card key
/// contains - so a test that checks what was stored looks an entry up by its key value.
/// </summary>
public static class ScenarioSettingsJson
{
    /// <summary>The section every dashboard setting is filed under, in both the file and its keys.</summary>
    public const string SettingsSection = "DockerUI";

    /// <summary>The member that names the card an entry describes — in every per-card list of either file.</summary>
    public const string KeyMember = "Key";

    /// <summary>The entry of a per-card list naming this card, or null when the card has none.</summary>
    public static JsonElement? FindEntry(JsonElement section, string keyMember, string cardKey)
    {
        if (section.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var entry in section.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.Object &&
                entry.TryGetProperty(keyMember, out var value) &&
                value.ValueKind == JsonValueKind.String &&
                value.GetString() == cardKey)
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>Whether the section carries any entry for this card.</summary>
    public static bool HasEntry(JsonElement section, string keyMember, string cardKey) =>
        FindEntry(section, keyMember, cardKey) is not null;

    /// <summary>
    /// The entries of a per-card list, read from a parsed document of either file: the settings file
    /// files its sections under 'DockerUI', the state file's are top level. One lookup for both,
    /// because a test that checks what was stored about a card should not have to remember which of
    /// the two files it belongs to — that is the distinction the files exist to make.
    /// </summary>
    public static IReadOnlyList<JsonElement> Records(JsonElement documentRoot, string listName)
    {
        var section =
            documentRoot.TryGetProperty(listName, out var inState)
                ? inState
                : documentRoot.TryGetProperty(SettingsSection, out var settingsSection) && settingsSection.TryGetProperty(listName, out var inSettings)
                    ? inSettings
                    : default;

        return section.ValueKind == JsonValueKind.Array
            ? [.. section.EnumerateArray()]
            : [];
    }

    /// <summary>
    /// The single entry of either file's per-card list that names this card. Throws when there is
    /// none: a test asking for a stored entry has just asked for the thing it expects to be there,
    /// and "it was not written at all" is the answer it needs to see.
    /// </summary>
    public static JsonElement EntryFor(JsonElement documentRoot, string listName, string cardKey) =>
        Records(documentRoot, listName).Single(entry =>
            entry.GetProperty(KeyMember).GetString() == cardKey);
}
