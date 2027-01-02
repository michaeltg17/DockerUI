using System.Text.Json;
using DockerUI.Api.Features.Apps.Hubs;
using DockerUI.Api.Settings;
using Microsoft.AspNetCore.SignalR;

namespace DockerUI.Api.Features.Apps.Background
{
    /// <summary>Allows endpoints to force a re-broadcast after they change state themselves.</summary>
    internal interface IAppStateMonitor
    {
        void ForgetLastSnapshot();
    }

    /// <summary>
    /// Polls the Docker daemon and pushes the app list to all clients whenever it
    /// changes. Also watches the settings files: when one is edited the
    /// configuration is reloaded so live settings (base URL, icons, per-app
    /// overrides, order, poll interval) apply on the next cycle.
    /// </summary>
    internal sealed partial class AppStateMonitor(
        AppService appService,
        IHubContext<AppAppsHub> hubContext,
        AppSettingsStore settingsStore,
        IConfigurationRoot configurationRoot,
        IWebHostEnvironment environment,
        ILogger<AppStateMonitor> logger) : BackgroundService, IAppStateMonitor
    {
        static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        readonly DateTimeOffset[] lastConfigWrites = [DateTimeOffset.MinValue, DateTimeOffset.MinValue];
        string? lastSnapshot;
        readonly Lock gate = new();

        public void ForgetLastSnapshot()
        {
            lock (gate)
            {
                lastSnapshot = null;
            }
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Give the host a moment to finish starting up before the first poll.
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false);

            while (!stoppingToken.IsCancellationRequested)
            {
                RefreshConfigurationIfChanged();
                var settings = CurrentSettings;

                try
                {
                    await PollAndBroadcastAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                //A transient daemon error must never kill the poll loop, so the catch is intentionally broad.
#pragma warning disable CA1031
                catch (Exception ex)
                {
                    LogPollFailed(logger, ex);
                }
#pragma warning restore CA1031

                //Clamped so a hot edit with an invalid value can never busy-loop the monitor.
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, settings?.PollIntervalSeconds ?? 5)), stoppingToken).ConfigureAwait(false);
            }
        }

        // Bound on every access, so a configuration reload (settings file edited) is picked up immediately.
        DockerUISettings? CurrentSettings => settingsStore.Current;

        async Task PollAndBroadcastAsync(CancellationToken cancellationToken)
        {
            var apps = await appService.GetAppsAsync(cancellationToken).ConfigureAwait(false);
            var snapshot = JsonSerializer.Serialize(apps, JsonOptions);

            bool changed;
            lock (gate)
            {
                changed = snapshot != lastSnapshot;
                lastSnapshot = snapshot;
            }

            if (!changed)
                return;

            await hubContext.Clients.All.SendAsync(AppAppsHub.AppsUpdatedEvent, apps, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// The standard configuration reload relies on file-system change events, which
        /// don't propagate through some bind mounts (e.g. Docker Desktop). As a
        /// fallback, edits are detected by the files' last write times and the
        /// configuration is reloaded explicitly.
        /// </summary>
        void RefreshConfigurationIfChanged()
        {
            string[] files =
            [
                Path.Combine(environment.ContentRootPath, "appsettings.json"),
                Path.Combine(environment.ContentRootPath, $"appsettings.{environment.EnvironmentName}.json"),
            ];

            var changed = new List<(int Index, DateTimeOffset Write)>();

            try
            {
                for (var i = 0; i < files.Length; i++)
                {
                    var path = files[i];

                    if (!File.Exists(path))
                        continue;

                    var lastWrite = File.GetLastWriteTimeUtc(path);

                    if (lastConfigWrites[i] == DateTimeOffset.MinValue)
                    {
                        lastConfigWrites[i] = lastWrite;
                        continue;
                    }

                    if (lastWrite != lastConfigWrites[i])
                        changed.Add((i, lastWrite));
                }

                if (changed.Count == 0)
                    return;

                configurationRoot.Reload();
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException)
            {
                // A transient read failure must not stop the monitor, let alone the host:
                // the settings save rewrites the file in place (a rename would detach a
                // bind mount), so a reload racing a save can hit a truncated file and an
                // unparsable document (InvalidDataException), not only a locked one. The
                // new write times are left unrecorded, so the reload is retried on the
                // next cycle and the last good configuration applies until then.
                LogConfigurationReloadFailed(logger, exception);
                return;
            }

            foreach (var (index, write) in changed)
                lastConfigWrites[index] = write;

            LogConfigurationReloaded(logger);
        }

        [LoggerMessage(
            Level = LogLevel.Warning,
            Message = "Failed to poll Docker state; will retry on the next cycle")]
        static partial void LogPollFailed(ILogger logger, Exception? exception);

        [LoggerMessage(
            Level = LogLevel.Information,
            Message = "Settings file changed; configuration reloaded (changes apply from the next poll)")]
        static partial void LogConfigurationReloaded(ILogger logger);

        [LoggerMessage(
            Level = LogLevel.Warning,
            Message = "Could not reload the configuration (the settings file may be in use); will retry on the next cycle")]
        static partial void LogConfigurationReloadFailed(ILogger logger, Exception? exception);
    }
}
