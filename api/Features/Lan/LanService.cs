using DockerUI.Api.Domain;
using DockerUI.Api.Exceptions;
using DockerUI.Api.Features.Apps;
using DockerUI.Api.Features.Apps.Hubs;
using DockerUI.Api.Features.Lan.Models;
using DockerUI.Api.Features.Settings;
using DockerUI.Api.Settings;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace DockerUI.Api.Features.Lan;

/// <summary>
/// The dashboard's LAN scanner: one scan at a time, its findings as rows, and the verbs that turn the
/// rows a person selects into cards.
/// </summary>
/// <remarks>
/// <para>
/// Nothing a scan reaches is on the dashboard by itself. A finding stays a row until the operator
/// selects it and asks for it, and only then does it become a card: a record of what was seen at that
/// endpoint in the state file, next to the same per-card settings any other kind of card has. That is
/// the difference from the first version of this feature, which added everything it found and left the
/// operator to hide what it got wrong.
/// </para>
/// <para>
/// A scan runs on its own rather than inside a request, because a subnet worth scanning is minutes of
/// work. Its state lives here for as long as the process does: a dialog that is closed and reopened
/// reads the scan it started instead of starting another, and the hub only carries copies of it.
/// </para>
/// <para>
/// A scan's rows are not persisted, on purpose. What the operator added has a record; what they left
/// alone was never a claim about the network worth keeping past the process that measured it.
/// </para>
/// </remarks>
internal sealed partial class LanService(
    LanScanner scanner,
    LanEnricher enricher,
    AppService appService,
    AppStateStore appStateStore,
    SettingsStore settingsStore,
    IOptionsMonitor<DockerUISettings> settings,
    IHubContext<AppAppsHub> hub,
    ILogger<LanService> logger) : IDisposable
{
    /// <summary>Endpoints fetched at once while a finding is named. A scan finds tens of them, not hundreds.</summary>
    const int EnrichConcurrency = 4;

    readonly Lock gate = new();
    readonly Dictionary<string, LanScanRow> rows = [];

    LanScanSnapshot current = LanScanSnapshot.Idle;
    CancellationTokenSource? cancellation;

    /// <summary>
    /// Which run the scan's callbacks belong to. A scan that was cancelled keeps reporting until its
    /// workers notice, and its counts must not arrive inside the counts of the scan that replaced it.
    /// </summary>
    long runId;

    /// <summary>
    /// Starts the scan a request asked for, or says why it will not.
    /// </summary>
    /// <remarks>
    /// One scan at a time: two of them on one network ask the same machines the same questions twice,
    /// and the second answer says no more about the network than the first. A second Start therefore
    /// answers 409 instead of starting a second job - the dialog reads the one that runs.
    /// </remarks>
    public LanScanSnapshot StartScan(string? subnet, LanPortRange? ports)
    {
        var options = LanScanOptions.Parse(subnet, ports);
        long startedRun;
        CancellationTokenSource started;

        lock (gate)
        {
            if (current.Stage == LanScanStage.Running)
                throw new ConflictException("A LAN scan is already running.");

            rows.Clear();
            current = new LanScanSnapshot(LanScanStage.Running, options, Rows: []);
            startedRun = ++runId;
            started = cancellation = new CancellationTokenSource();
        }

        // The run carries its own token, and the task that carries it is cancellable by that same
        // token: a scan stopped in the moment between starting and starting has nothing to run, and
        // CancelScan has already left the snapshot saying it was stopped.
        _ = Task.Run(() => RunAsync(options, startedRun, started.Token), started.Token);

        return current;
    }

    /// <summary>Everything the current scan knows, as the dialog reads it.</summary>
    public LanScanSnapshot Snapshot()
    {
        lock (gate)
            return current;
    }

    /// <summary>
    /// Stops a running scan where it stands. The rows it reached stay: a scan that was stopped found
    /// what it found, and the person came to the dialog to decide about that list.
    /// </summary>
    public LanScanSnapshot CancelScan()
    {
        lock (gate)
        {
            if (current.Stage != LanScanStage.Running)
                return current;

            current = current with { Stage = LanScanStage.Cancelled };
            cancellation?.Cancel();
        }

        return current;
    }

    /// <summary>
    /// Turns the rows a person selected into cards: the record of what was seen at the endpoint, and the
    /// one setting that says whether the card is seen. Adding a card that was hidden before clears the
    /// hiding - which is what "add it after all" has to mean.
    /// </summary>
    /// <remarks>
    /// Hiding is the half the first scanner could not do: a service that answers on the LAN and is not
    /// wanted on the dashboard becomes an ordinary hidden card, and stays out of the grid and out of the
    /// next scan's list.
    /// <para>
    /// The rows that were acted on leave the list: the operator has decided about them, and a list that
    /// went on offering an endpoint after it had become a card would read as a scan that had not
    /// finished. Unknown keys are ignored, which is what makes a repeated submit harmless rather than wrong.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<string>> WriteCardsAsync(
        IReadOnlyList<string> keys,
        bool hidden,
        CancellationToken cancellationToken)
    {
        List<LanScanRow> selected;

        lock (gate)
            selected = [.. keys.Distinct(StringComparer.Ordinal).Where(rows.ContainsKey).Select(key => rows[key])];

        if (selected.Count == 0)
            return [];

        // The record of the endpoint and the setting about the card are written together: the first is
        // what makes a discovered card exist at all, the second is what makes it seen or not seen.
        // Either on its own would be half a card.
        appStateStore.SaveLanScan(
            [.. selected.Select(row => new ObservedLanCard
            {
                Key = row.Key,
                Url = row.Url,
                Title = string.IsNullOrWhiteSpace(row.Title) ? null : row.Title,
                Icon = string.IsNullOrWhiteSpace(row.Icon) ? null : row.Icon,
            })],
            removedKeys: []);

        foreach (var row in selected)
            settingsStore.SaveAppHidden(row.Key, hidden);

        LanScanSnapshot withoutSelected;

        lock (gate)
        {
            foreach (var row in selected)
                rows.Remove(row.Key);

            withoutSelected = current with { Rows = [.. rows.Values] };
            current = withoutSelected;
        }

        await SendAsync(AppAppsHub.LanScanUpdatedEvent, withoutSelected, cancellationToken);
        await PushAppsAsync(cancellationToken);
        LogCardsWritten(logger, selected.Count, hidden ? "hidden" : "visible");

        return [.. selected.Select(row => row.Key)];
    }

    /// <summary>
    /// Re-fetches what one discovered card's endpoint shows - its title and icon - and records the new
    /// answer. 404s for a card the dashboard never discovered.
    /// </summary>
    public async Task RescanCardAsync(string cardKey, CancellationToken cancellationToken)
    {
        if (appStateStore.FindLanCard(cardKey) is not { Url.Length: > 0 } observed)
            throw new AppNotFoundException(cardKey);

        var enrichment = await enricher.FetchAsync(new Uri(observed.Url), cancellationToken).ConfigureAwait(false);

        appStateStore.SaveLanScan(
            [observed with { Title = enrichment.Title ?? observed.Title, Icon = enrichment.IconDataUri ?? observed.Icon }],
            removedKeys: []);
    }

    /// <remarks>
    /// The run and its token are the pair <see cref="StartScan"/> made under the lock: a cancelled scan
    /// keeps working for a moment, and what it reports must not land in the counts of the scan that
    /// replaced it.
    /// </remarks>
    async Task RunAsync(LanScanOptions options, long run, CancellationToken cancellationToken)
    {
        var lanSettings = settings.CurrentValue.Lan ?? new LanSettings();
        var covered = await GetCoveredEndpointsAsync(cancellationToken).ConfigureAwait(false);
        using var enrichThrottle = new SemaphoreSlim(EnrichConcurrency);

        try
        {
            await scanner.ScanAsync(
                options,
                lanSettings,
                progress => UpdateProgressAsync(progress, run),
                async finding =>
                {
                    if (AppKey.LanEndpointOf(finding.Url) is not { } endpoint)
                        return;

                    // One row per endpoint, whatever found it: the port sweep and the mDNS browse name
                    // the same service more often than not.
                    if (IsRowOf(endpoint))
                        return;

                    Enrichment enrichment;

                    await enrichThrottle.WaitAsync(cancellationToken);

                    try
                    {
                        enrichment = await enricher.FetchAsync(new Uri(finding.Url), cancellationToken);
                    }
                    finally
                    {
                        enrichThrottle.Release();
                    }

                    await AddRowAsync(
                        finding.Url,
                        endpoint,
                        enrichment,
                        covered.TryGetValue(endpoint, out var coverage) ? coverage : null,
                        run,
                        cancellationToken);
                },
                cancellationToken).ConfigureAwait(false);

            await FinishAsync(run, LanScanStage.Completed);
        }
        catch (Exception exception) when (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
        {
            // Stopped on purpose: the rows it reached and the counts it made stay as they are.
            await FinishAsync(run, LanScanStage.Cancelled);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or FormatException)
        {
            // The reasons a scan cannot go on are all about what it was asked to look at: a range it
            // cannot read, a network wider than anything should be swept. The answer says which, and the
            // dialog says it.
            await FinishAsync(run, LanScanStage.Failed, exception.Message);
            LogScanFailed(logger, exception.Message);
        }
    }

    /// <summary>
    /// The endpoints a card already opens, with the kind of card that opens it.
    /// </summary>
    /// <remarks>
    /// Read once per scan, not per finding: these are the cards as the scan started, which is the
    /// statement a row's reason makes. An endpoint the operator added during this scan is marked by the
    /// dialog, which knows what it asked for, not by a scan that finished before it.
    /// </remarks>
    async Task<Dictionary<(string Host, int Port), Coverage>> GetCoveredEndpointsAsync(CancellationToken cancellationToken)
    {
        var covered = new Dictionary<(string Host, int Port), Coverage>();

        foreach (var app in await appService.GetAppsAsync(cancellationToken).ConfigureAwait(false))
        {
            var reason = app.Source switch
            {
                AppSource.Docker or AppSource.Kubernetes => LanCoverageReason.CoveredByRuntime,
                AppSource.Shortcut => LanCoverageReason.ExistingShortcut,
                AppSource.Lan => LanCoverageReason.ExistingCard,
                _ => (LanCoverageReason?)null,
            };

            if (reason is null || app.Url is not { } url)
                continue;

            // A shortcut may name a host under a name a person chose; it is the address a browser would
            // use, and the one a scan reaches, that decide whether it is the same endpoint.
            if (AppKey.LanEndpointOf(url.ToString()) is { } endpoint)
                covered[endpoint] = new Coverage(app.Key, reason.Value);
        }

        // A runtime card opens more than the one url it shows: every port a running container publishes
        // on the host the dashboard is served from belongs to a card that already exists, and an
        // address-named row beside the stack's own card would be noise.
        foreach (var endpoint in await appService.GetReachableAddressesAsync(cancellationToken).ConfigureAwait(false))
            covered.TryAdd(endpoint, new Coverage(null, LanCoverageReason.CoveredByRuntime));

        // A hidden discovered card is not in the card list, and an endpoint somebody hid on purpose is
        // the one a scan must not offer again.
        foreach (var record in appStateStore.LanCards)
            if (record.Url is { Length: > 0 } url && AppKey.LanEndpointOf(url) is { } endpoint && IsHidden(record.Key))
                covered.TryAdd(endpoint, new Coverage(record.Key, LanCoverageReason.ExistingCard));

        return covered;
    }

    bool IsHidden(string? key) =>
        !string.IsNullOrEmpty(key)
        && settingsStore.Current?.Apps is { } entries
        && entries.Any(entry => string.Equals(entry.Key, key, StringComparison.Ordinal) && entry.Hidden);

    bool IsRowOf((string Host, int Port) endpoint)
    {
        lock (gate)
            return rows.ContainsKey(AppKey.Lan(endpoint.Host, endpoint.Port));
    }

    async Task AddRowAsync(
        string url,
        (string Host, int Port) endpoint,
        Enrichment enrichment,
        Coverage? coverage,
        long run,
        CancellationToken cancellationToken)
    {
        var key = AppKey.Lan(endpoint.Host, endpoint.Port);
        var row = new LanScanRow(
            key,
            endpoint.Host,
            endpoint.Port,
            url,
            AppKey.DefaultNameOf(key) ?? url,
            enrichment.Title,
            enrichment.IconDataUri,
            enrichment.AnsweredHttp ? LanEndpointKind.Web : LanEndpointKind.Other,
            coverage?.Reason,
            coverage?.Key);

        LanScanSnapshot? updated = null;

        lock (gate)
        {
            // A finding that arrives after its scan was stopped belongs to a list nobody is reading any
            // more: the run that replaced it started from an empty one.
            if (run == runId)
            {
                rows[key] = row;
                updated = current with { Rows = [.. rows.Values] };
                current = updated;
            }
        }

        if (updated is not null)
            await PublishAsync(updated, cancellationToken);
    }

    Task UpdateProgressAsync(LanScanProgress progress, long run)
    {
        LanScanSnapshot? updated = null;

        lock (gate)
        {
            if (run == runId)
            {
                // The stage is not checked: the counts of a scan that was just stopped are exactly the
                // ones its list was made from, and a dialog watching a cancelled scan needs them to say
                // where it stopped. What must not arrive is a stopped scan's counts inside a newer run -
                // which is what the run is for.
                current = current with { Progress = progress };
                updated = current;
            }
        }

        // No cancellation token: a count is worth delivering while the scan itself is being stopped, and a
        // push that loses the race is one the next count repeats.
        return updated is null ? Task.CompletedTask : PublishAsync(updated, CancellationToken.None);
    }

    /// <summary>
    /// Ends the run and says so. The stage and the last counts go out together, because a dialog that is
    /// open when a scan finishes has to be able to stop its spinner on the snapshot that says it is over -
    /// and the scan's own token is the thing that was cancelled, so the push is made without one.
    /// </summary>
    async Task FinishAsync(long run, LanScanStage stage, string? error = null)
    {
        LanScanSnapshot? final = null;

        lock (gate)
        {
            if (run == runId)
            {
                current = current with { Stage = stage, Error = error };
                final = current;
            }
        }

        if (final is not null)
            await PublishAsync(final, CancellationToken.None);
    }

    Task PublishAsync(LanScanSnapshot snapshot, CancellationToken cancellationToken) =>
        SendAsync(AppAppsHub.LanScanUpdatedEvent, snapshot, cancellationToken);

    async Task PushAppsAsync(CancellationToken cancellationToken)
    {
        var apps = await appService.GetAppsAsync(cancellationToken).ConfigureAwait(false);
        await SendAsync(AppAppsHub.AppsUpdatedEvent, apps, cancellationToken);
    }

    /// <summary>
    /// Sends a hub event, and says so when it cannot.
    /// </summary>
    /// <remarks>
    /// A push that did not arrive says nothing about the network: it means the dialog is closed or the
    /// app is stopping, and the next snapshot or the dialog's next read says the same thing. Failing a
    /// scan over it would be a scan that stopped because nobody was watching.
    /// </remarks>
    async Task SendAsync(string method, object payload, CancellationToken cancellationToken)
    {
        try
        {
            await hub.Clients.All.SendAsync(method, payload, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogPushFailed(logger, method, exception.Message);
        }
    }

    /// <summary>
    /// Ends the scan this service holds, if one is still running. The dashboard is the scan's only
    /// host: when it stops, the search stops with it, and nothing about the scan outlives the process.
    /// </summary>
    public void Dispose()
    {
        lock (gate)
        {
            cancellation?.Cancel();
            cancellation?.Dispose();
        }
    }

    /// <summary>A card that already opens an endpoint, and what kind of card it is. A published port covered without a card of its own has no key.</summary>
    sealed record Coverage(string? Key, LanCoverageReason Reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "The LAN scan made {Count} endpoint(s) into cards ({Outcome}).")]
    private static partial void LogCardsWritten(ILogger logger, int count, string outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The LAN scan could not push '{Method}': {Message}")]
    private static partial void LogPushFailed(ILogger logger, string method, string message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The LAN scan stopped: {Message}")]
    private static partial void LogScanFailed(ILogger logger, string message);
}
