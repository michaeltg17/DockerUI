using System.Text.Json;
using System.Text.Json.Nodes;

namespace DockerUI.Api.Settings;

/// <summary>
/// The single owner of <c>appstate.json</c>: the file the dashboard writes for itself, in the state
/// directory <see cref="AppStateLocation"/> resolved at boot. Every read-modify-write goes through
/// <see cref="Update"/> under one lock, and a save writes the new content to a temporary file and
/// copies it over the original in place - the same discipline as <see cref="AppSettingsStore"/>, so the
/// two files behave alike when something else has the file open, and a state file that is bind-mounted
/// keeps its mount.
/// </summary>
/// <remarks>
/// <para>
/// The difference from the settings file follows from what the two files are for. An unreadable
/// <em>settings</em> file describes the deployment wrongly, so the boot refuses it and names the
/// key. An unreadable <em>state</em> file is the program's own file, rebuilt from observation on the
/// next poll: refusing to boot over it would cost the operator's intent as well, for a file that holds
/// only badges and snapshots. So a damaged state file is logged and read as empty, and the next write
/// replaces it.
/// </para>
/// <para>
/// The two stores hold separate locks and neither is ever taken inside the other. Nothing here treats
/// "settings and state" as one step, because the operations that would want it are one-sided: an
/// observation never writes settings, and an intention never writes state.
/// </para>
/// </remarks>
internal sealed partial class AppStateStore(AppStateLocation location, ILogger<AppStateStore> logger)
{
    /// <summary>The file's name, inside the state directory.</summary>
    public const string FileName = "appstate.json";

    /// <summary>The name of the scratch file a save writes, inside the state directory.</summary>
    const string TemporaryFileName = "appstate.save.tmp";

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    readonly Lock gate = new();

    /// <summary>The path this deployment's state file lives at - for a log line or an error, never a guess.</summary>
    public string FilePath => location.FilePath(FileName);

    /// <summary>
    /// What the state file says right now. Read from disk on every access rather than cached: the file
    /// is small, it is read once per poll (and once per card lookup in a kubernetes deployment), and
    /// this way a change made outside this process - a restore, an operator emptying the file, a volume
    /// that went away - is visible on the next read without a file watch.
    /// </summary>
    public ObservedState? Current => Bind(LoadTree());

    /// <summary>
    /// Whether a card still carries the 'new' badge, per <see cref="ObservedState.IsNewCard"/>.
    /// No state file at all is the dashboard's first observation, which tags nothing.
    /// </summary>
    public bool IsNew(string cardKey) => Current?.IsNewCard(cardKey) ?? false;

    /// <summary>
    /// Folds the card keys the app list just built into the observed baseline: the first observation
    /// writes the whole baseline without tagging anything, a later one appends the keys it has not seen
    /// and flags those 'new' until the first interaction clears the flag. A steady state writes
    /// nothing, so the polling never keeps the file busy and never re-tags anything.
    /// </summary>
    public void MarkAppsObserved(IReadOnlyCollection<string> cardKeys) =>
        Update(root =>
        {
            if (root[nameof(ObservedState.KnownApps)] is not JsonArray knownApps)
            {
                // The first observation is the baseline: everything seen now was already there.
                root[nameof(ObservedState.KnownApps)] = new JsonArray([.. cardKeys.Select(key => (JsonNode)key)]);
                return true;
            }

            var unseen = cardKeys.Where(key => !ContainsText(knownApps, key)).ToList();

            if (unseen.Count == 0)
                return false;

            foreach (var key in unseen)
            {
                knownApps.Add((JsonNode)key);
                CardEntries.Entry(root, nameof(ObservedState.Apps), key)[nameof(ObservedCard.New)] = true;
            }

            return true;
        });

    /// <summary>
    /// Clears a card's 'new' flag after the first interaction with it. The flag defaults to false, so
    /// only the set case is stored, and the entry is dropped once nothing else is left in it.
    /// </summary>
    public void MarkAppSeen(string cardKey) =>
        Update(root =>
        {
            if (root[nameof(ObservedState.Apps)] is not JsonArray entries)
                return false;

            var index = CardEntries.IndexOf(entries, cardKey);

            if (index < 0 || entries[index] as JsonObject is not { } entry)
                return false;

            if (entry[nameof(ObservedCard.New)] is not JsonValue flag || !flag.TryGetValue(out bool isNew) || !isNew)
                return false;

            entry.Remove(nameof(ObservedCard.New));
            return CardEntries.Prune(root, nameof(ObservedState.Apps), cardKey);
        });

    /// <summary>
    /// Stores the replica count a kubernetes workload had before it stopped, so 'Start' can restore its
    /// size. Null removes it (a workload with no scale of its own, e.g. a DaemonSet).
    /// </summary>
    public void SaveLastReplicas(string cardKey, int? replicas) =>
        Update(root =>
        {
            var entry = CardEntries.Entry(root, nameof(ObservedState.Apps), cardKey);

            if (entry[nameof(ObservedCard.LastReplicas)] is JsonValue stored &&
                stored.TryGetValue(out int? current) &&
                current == replicas)
            {
                return false;
            }

            if (replicas is null)
                entry.Remove(nameof(ObservedCard.LastReplicas));
            else
                entry[nameof(ObservedCard.LastReplicas)] = replicas.Value;

            return CardEntries.Prune(root, nameof(ObservedState.Apps), cardKey);
        });

    /// <summary>The replica count remembered for a card, or null when none was.</summary>
    public int? FindLastReplicas(string cardKey) => Find(cardKey)?.LastReplicas;

    /// <summary>The pod spec snapshotted for a card, or null when there is none.</summary>
    public string? FindPodSpec(string cardKey) => Find(cardKey)?.PodSpec;

    /// <summary>
    /// Stores the spec snapshot taken of a standalone pod, so the pod can be recreated after a stop. An
    /// empty spec removes it.
    /// </summary>
    public void SavePodSpec(string cardKey, string? spec) =>
        Update(root =>
        {
            var entry = CardEntries.Entry(root, nameof(ObservedState.Apps), cardKey);

            return CardEntries.SetValue(entry, nameof(ObservedCard.PodSpec), string.IsNullOrEmpty(spec) ? null : spec)
                && CardEntries.Prune(root, nameof(ObservedState.Apps), cardKey);
        });

    /// <summary>What this file knows about one card, or null when it knows nothing about it.</summary>
    ObservedCard? Find(string cardKey) =>
        Current?.Apps is { } entries
            ? entries.FirstOrDefault(entry => string.Equals(entry.Key, cardKey, StringComparison.Ordinal))
            : null;

    /// <summary>
    /// The services this dashboard has found on the LAN, one per endpoint. They are cards like any
    /// other, and the operator's settings for them (hidden, name, order) are keyed by the same key.
    /// </summary>
    public IReadOnlyList<ObservedLanCard> LanCards => Current?.LanCards ?? [];

    /// <summary>What a scan saw at one endpoint, or null when the dashboard has never been there.</summary>
    public ObservedLanCard? FindLanCard(string cardKey) =>
        Current?.LanCards is { } cards
            ? cards.FirstOrDefault(card => string.Equals(card.Key, cardKey, StringComparison.Ordinal))
            : null;

    /// <summary>
    /// Records what a scan saw at each endpoint and drops the endpoints whose card is gone - one the
    /// runtime surfaces by itself now, for instance. One write for the whole scan, so the file is never
    /// left holding half of what the scan found, and a scan that found nothing new writes nothing.
    /// </summary>
    public void SaveLanScan(IReadOnlyList<ObservedLanCard> found, IReadOnlyList<string> removedKeys) =>
        Update(root =>
        {
            var changed = false;

            foreach (var cardKey in removedKeys)
                changed |= CardEntries.Remove(root, nameof(ObservedState.LanCards), cardKey);

            foreach (var card in found)
            {
                var entry = CardEntries.Entry(root, nameof(ObservedState.LanCards), card.Key!);

                changed |= CardEntries.SetValue(entry, nameof(ObservedLanCard.Url), card.Url);
                changed |= CardEntries.SetValue(entry, nameof(ObservedLanCard.Title), OrNull(card.Title));
                changed |= CardEntries.SetValue(entry, nameof(ObservedLanCard.Icon), OrNull(card.Icon));
            }

            return changed;
        });

    static string? OrNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>
    /// Reads the file, applies <paramref name="mutate"/> and writes it back when that reported a change
    /// - all under the one lock, so concurrent observations cannot lose each other's write.
    /// </summary>
    void Update(Func<JsonObject, bool> mutate)
    {
        lock (gate)
        {
            var root = LoadTree();

            if (!mutate(root))
                return;

            PruneEmptyLists(root);
            Save(root);
        }
    }

    /// <summary>
    /// Drops the lists that ended up empty: a file of empty lists reads as a decision somebody made.
    /// </summary>
    static void PruneEmptyLists(JsonObject root)
    {
        foreach (var name in new[] { nameof(ObservedState.KnownApps), nameof(ObservedState.Apps), nameof(ObservedState.LanCards) })
        {
            if (root[name] is JsonArray list && list.Count == 0)
                root.Remove(name);
        }
    }

    JsonObject LoadTree()
    {
        if (!File.Exists(FilePath))
            return [];

        try
        {
            return JsonNode.Parse(File.ReadAllText(FilePath)) is JsonObject root
                ? root
                : throw new InvalidOperationException("The file does not contain a JSON object.");
        }
        // Reading the program's own file is not where a deployment gets refused: see the remarks.
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            LogStateFileIgnored(logger, FilePath, exception.Message);

            return [];
        }
    }

    void Save(JsonObject root)
    {
        var temporaryPath = location.FilePath(TemporaryFileName);
        File.WriteAllText(temporaryPath, root.ToJsonString(Json) + Environment.NewLine);

        using var input = File.OpenRead(temporaryPath);
        using var output = new FileStream(
            FilePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read | FileShare.Write | FileShare.Delete);
        input.CopyTo(output);

        try
        {
            File.Delete(temporaryPath);
        }
        catch (IOException)
        {
            // The content is in place; a leftover scratch file is overwritten by the next save.
        }
    }

    static ObservedState? Bind(JsonObject root) => root.Deserialize<ObservedState>(Json);

    static bool ContainsText(JsonArray list, string value) =>
        list.Any(node => node is JsonValue text && text.TryGetValue(out string? candidate) && string.Equals(candidate, value, StringComparison.Ordinal));

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "The app state file '{Path}' could not be read ({Reason}); starting from an empty state. The dashboard's own observations rewrite it, so this costs the 'new' badges and any stored pod snapshots, not the settings.")]
    static partial void LogStateFileIgnored(ILogger logger, string path, string reason);
}
