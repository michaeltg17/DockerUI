namespace DockerUI.Api.Settings;

/// <summary>
/// What the dashboard knows that nobody told it: the cards it has already seen (which is what makes a
/// later one look <em>new</em>), the facts a runtime needs to bring something back the way it was, and
/// the endpoints it discovered. <see cref="AppStateStore"/> owns the file it is read from and written
/// to - <c>appstate.json</c> in the state directory - because it is written by the program, not by the
/// person: settings are intent, and intent is the part that belongs in git.
/// </summary>
/// <remarks>
/// Named for what it holds rather than for its file, and not <c>AppState</c>: <see cref="DockerUI.Api.Domain.AppState"/>
/// is the running/stopped state of an app, and both types are in scope wherever a card is built.
///
/// Per-card entries name their card in a <c>Key</c> <em>value</em>, exactly as the settings file's do
/// (see <see cref="AppUserSettings.Key"/> for why a card key can never be a JSON property name). This
/// file is not bound through the configuration system, so the ':' in a key would be harmless here - the
/// shape is shared anyway, so one rule explains both files and a reader who knows one knows the other.
/// </remarks>
internal sealed record ObservedState
{
    /// <summary>
    /// Every card key the dashboard has had in front of it. The first observation is the baseline, so
    /// nothing it contains is tagged; a key that appears after it is tagged until the operator looks at
    /// the card. Growth is intentional: a card that was seen once and is gone now must not come back
    /// looking new when it returns.
    /// </summary>
    public IReadOnlyList<string>? KnownApps { get; init; }

    /// <summary>The facts observed about one card, one entry per card that has any.</summary>
    public IReadOnlyList<ObservedCard>? Apps { get; init; }

    /// <summary>
    /// The services found on the LAN, one per endpoint. They are here rather than in the settings
    /// file because a discovered service is not something anyone chose: its address, page title and
    /// favicon are what the dashboard saw. The operator's decisions about such a card - hidden, name,
    /// position in the order - are per-card settings like any other card's ('DockerUI:Apps'), keyed by
    /// the same card key.
    /// </summary>
    public IReadOnlyList<ObservedLanCard>? LanCards { get; init; }

    /// <summary>
    /// Whether a card still carries the 'new' badge: its entry holds the flag until the first
    /// interaction clears it, and a key outside the baseline is tagged by the very observation that
    /// found it - which is the same poll, before the flag is written. No baseline means this is the
    /// dashboard's first observation, which tags nothing.
    /// </summary>
    public bool IsNewCard(string cardKey) =>
        (Apps is { } entries &&
            entries.FirstOrDefault(entry => string.Equals(entry.Key, cardKey, StringComparison.Ordinal)) is { New: true }) ||
        (KnownApps is { } knownApps && !knownApps.Contains(cardKey, StringComparer.Ordinal));
}

/// <summary>
/// What the dashboard observed about one card. Deliberately not a superset of
/// <see cref="AppUserSettings"/>: a member belongs here when the program wrote it because it saw
/// something, and there when a person wrote it because they wanted something.
/// </summary>
internal sealed record ObservedCard
{
    /// <summary>Which card this describes: its card key (the grammar is on <see cref="DockerUI.Api.Domain.AppKey"/>).</summary>
    public string? Key { get; init; }

    /// <summary>
    /// Detected after the dashboard's first observation and not yet interacted with. The first
    /// interaction clears it; nothing else does, so a badge cannot quietly come back.
    /// </summary>
    public bool New { get; init; }

    /// <summary>
    /// The replica count a kubernetes workload had before it was last stopped, so 'Start' can bring it
    /// back at the same size - the cluster forgets the count when a workload scales to zero. Never set
    /// for a docker card.
    /// </summary>
    public int? LastReplicas { get; init; }

    /// <summary>
    /// The spec (json) taken when the dashboard first saw a standalone pod: a pod has no controller to
    /// recreate it, so 'Start' and 'Restart' restore it from this. Never set for a docker card or for a
    /// pod that has a controller.
    /// </summary>
    public string? PodSpec { get; init; }
}

/// <summary>
/// One service the dashboard found on the LAN: the endpoint it opens (its card key,
/// 'Lan:&lt;host&gt;:&lt;port&gt;') and what reaching that endpoint showed - the url to open, the page's title,
/// its icon. Nothing a person chose is in here: the name a person gives such a card, and whether they
/// hid it, are settings (<see cref="AppUserSettings"/>).
/// </summary>
internal sealed record ObservedLanCard
{
    /// <summary>Which card this describes: the endpoint's card key (the grammar is on <see cref="DockerUI.Api.Domain.AppKey"/>).</summary>
    public string? Key { get; init; }

    /// <summary>The url the card opens, as the scan built it.</summary>
    public string? Url { get; init; }

    /// <summary>The page's title, from the enricher; null when the page had none.</summary>
    public string? Title { get; init; }

    /// <summary>The page's icon as a data uri, from the enricher; null when it had none.</summary>
    public string? Icon { get; init; }
}
