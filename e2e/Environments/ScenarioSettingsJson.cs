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
}
