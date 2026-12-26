using DockerUI.Api.Features.Lan.Models;

namespace DockerUI.Api.Features.Lan;

/// <summary>
/// The counts of one running scan: what it has asked, what answered, how many endpoints it reached, and
/// how often it says so.
/// </summary>
/// <remarks>
/// <para>
/// The totals are fixed when the run is made - the addresses the subnet contains minus the ones the
/// settings exclude, then the live addresses times the ports to sweep - so one run reports a monotonic
/// progress bar. The counts describe what the scan <em>did</em>, so the last report of a cancelled scan is
/// an honest record of where it stopped rather than a reset.
/// </para>
/// <para>
/// The port pass counts one probe per completed connect, the only unit that advances while a machine is
/// being swept, so a pass ends exactly at its total: a port that refused counts as completed just as one
/// that answered does.
/// </para>
/// <para>
/// A /16 asks for ten million counts, so they are kept exactly and pushed at a distance - one push at a
/// time, no closer together than <see cref="PublishInterval"/>. Ordinary counts are not awaited: a scan
/// that stopped to write to a socket would be a scan slowed down by a browser that is not there. The two
/// reports that are awaited are the ones that change what the dialog shows - the pass beginning, and the
/// run ending - because a dialog that is open when a scan finishes has to be able to stop its spinner on
/// the snapshot that says so.
/// </para>
/// </remarks>
sealed class LanScanProgressReporter(int hostsTotal, int hostsSkipped, Func<LanScanProgress, Task> publish) : IDisposable
{
    /// <summary>How far apart two pushes of the same pass are, when a pass counts faster than anyone reads.</summary>
    private static readonly TimeSpan PublishInterval = TimeSpan.FromSeconds(1);

    private readonly Lock gate = new();
    private readonly SemaphoreSlim publishLock = new(1, 1);
    private readonly Func<LanScanProgress, Task> publish = publish;

    private LanScanProgress latest = new()
    {
        Phase = LanScanPhase.Liveness,
        HostsTotal = hostsTotal,
        HostsSkipped = hostsSkipped,
    };

    private DateTimeOffset lastPublishedAt = DateTimeOffset.MinValue;
    private int publishInFlight;

    /// <summary>The counts as they stand, without pushing them.</summary>
    internal LanScanProgress Snapshot()
    {
        lock (gate)
            return latest;
    }

    /// <summary>
    /// Says the port pass has begun and what it covers: the addresses that answered, or, when the first
    /// pass could ask nothing, every address in the range - which is why the caller says how many, and how
    /// many ports each of them will be asked.
    /// </summary>
    internal Task EnterPortPassAsync(int addressesToSweep, int probesPerAddress)
    {
        lock (gate)
            latest = latest with
            {
                Phase = LanScanPhase.Ports,
                HostsChecked = addressesToSweep,
                ProbesTotal = (long)addressesToSweep * probesPerAddress,
            };

        return ReportAsync();
    }

    internal void HostChecked()
    {
        lock (gate)
            latest = latest with { HostsChecked = latest.HostsChecked + 1 };

        Report();
    }

    internal void HostAlive()
    {
        lock (gate)
            latest = latest with { HostsAlive = latest.HostsAlive + 1 };
    }

    internal void ProbeCompleted()
    {
        lock (gate)
            latest = latest with { ProbesCompleted = latest.ProbesCompleted + 1 };

        Report();
    }

    internal void EndpointFound()
    {
        lock (gate)
            latest = latest with { EndpointsFound = latest.EndpointsFound + 1 };
    }

    /// <summary>Pushes the counts as they stand, at most one push at a time and no closer than the interval.</summary>
    void Report()
    {
        if (DateTimeOffset.UtcNow - lastPublishedAt < PublishInterval)
            return;

        if (Interlocked.CompareExchange(ref publishInFlight, 1, 0) != 0)
            return;

        _ = PublishAsync(Snapshot());

        async Task PublishAsync(LanScanProgress progress)
        {
            try
            {
                await publish(progress).ConfigureAwait(false);
            }
            finally
            {
                lock (gate)
                    lastPublishedAt = DateTimeOffset.UtcNow;

                Interlocked.Exchange(ref publishInFlight, 0);
            }
        }
    }

    /// <summary>
    /// Pushes the counts and waits for it to be handed on. A pass beginning and a run ending are a change
    /// of state, not one more count, so they wait their turn behind any push already going.
    /// </summary>
    internal async Task ReportAsync()
    {
        await publishLock.WaitAsync().ConfigureAwait(false);

        try
        {
            await publish(Snapshot()).ConfigureAwait(false);

            lock (gate)
                lastPublishedAt = DateTimeOffset.UtcNow;
        }
        finally
        {
            publishLock.Release();
        }
    }

    /// <summary>The run is over, and its counts stopped mattering with it.</summary>
    public void Dispose() => publishLock.Dispose();
}
