using Api.Domain;

namespace Api.Settings
{
    /// <summary>
    /// All dashboard configuration, bound from the 'DockerUI' section of
    /// appsettings.json (hot-reloaded via IOptionsMonitor; see the wiki).
    /// </summary>
#pragma warning disable CA1056 // URL-like members stay strings so one bad value degrades gracefully instead of invalidating the whole settings
    internal record DockerUISettings
    {
        public const string Section = "DockerUI";
        public const string DefaultName = "Docker UI";

        /// <summary>The container runtime backends the dashboard can be bound to.</summary>
        public const string BackendDocker = "docker";
        public const string BackendKubernetes = "kubernetes";

        /// <summary>
        /// The Docker daemon's socket ('docker' backend): a unix socket path or a Windows
        /// pipe. Required in docker mode; ignored in kubernetes mode.
        /// </summary>
        public string DockerSocketPath { get; set; } = string.Empty;

        public required int PollIntervalSeconds { get; set; }

        /// <summary>
        /// The container runtime backend: 'docker' (the default, through the daemon socket)
        /// or 'kubernetes' (a Kubernetes API server, for daemonless setups such as Talos
        /// OS). Changing it requires a restart.
        /// </summary>
        public string Backend { get; set; } = BackendDocker;

        /// <summary>Kubernetes backend settings; ignored in docker mode.</summary>
        public KubernetesSettings? Kubernetes { get; set; }

        /// <summary>
        /// Custom dashboard name shown as the page title, e.g. 'Home Server'.
        /// When unset, <see cref="DefaultName"/> is used.
        /// </summary>
        public string Name { get; set; } = DefaultName;

        /// <summary>
        /// Base URL (scheme + host) used to resolve app URLs, e.g.
        /// 'http://192.168.1.46:5000'. Wins over auto-detection from the
        /// client request. When unset, the host of the most recent client
        /// request is used (falling back to 'localhost').
        /// </summary>
        public string? BaseUrl { get; set; }

        /// <summary>
        /// The directory the dashboard writes its own files to: the session key ring and the
        /// app-state file. Unset, that is the directory the application runs from — the
        /// behaviour every version so far has had, so no existing deployment has to change.
        /// A relative value is taken relative to that directory. Set it to a path the
        /// deployment mounts (a volume, host path or PVC), and the state outlives the
        /// container; the image pre-creates the conventional one (<c>/var/lib/dockerui</c>) so
        /// an empty volume mounted there is owned by the dashboard's user instead of root.
        /// Read at boot only: changing it means restarting the container. It is the settings
        /// file's key or nothing — setting it there and also as <c>DockerUI__DataPath</c>
        /// fails the boot rather than letting the two resolve in some order nobody chose.
        /// </summary>
        public string? DataPath { get; set; }

        /// <summary>
        /// Whether 500 responses include the exception's details (its message and type)
        /// instead of a generic message. Defaults to true; set it to false to keep
        /// internal details out of non-development responses.
        /// </summary>
        public bool ShowInternalServerErrorDetails { get; set; } = true;

        /// <summary>Image-to-icon mappings that extend or override the built-in catalog.</summary>
        public IReadOnlyCollection<AppIconMapping>? Icons { get; set; }

        /// <summary>
        /// Per-card overrides (display name, icon, url, hidden, color), one entry per card, each
        /// naming the card by its qualified key — see <see cref="Api.Domain.AppKey"/> for the
        /// grammar. A list rather than a map because this file is bound through the configuration
        /// system, which splits object keys on ':'. An entry whose key is only an app name came
        /// from an older version: the settings validator names it, and nothing is read from it.
        /// </summary>
        public IReadOnlyCollection<AppUserSettings>? Apps { get; set; }

        /// <summary>
        /// User-defined shortcut links shown as cards on the dashboard, persisted in this
        /// file (the shortcut endpoints edit this section). Their identity inside this list is
        /// the shortcut's name; the card key is derived from it (or, for a discovered service,
        /// from the endpoint its url opens).
        /// </summary>
        public IReadOnlyCollection<Shortcut>? Shortcuts { get; set; }

        /// <summary>
        /// Custom display order: the card keys, in order; everything else follows
        /// alphabetically. Written by the dashboard from the keys it was served.
        /// </summary>
        public IReadOnlyCollection<string>? Order { get; set; }

        /// <summary>
        /// The card keys the dashboard has observed so far: the baseline that
        /// separates apps that were already there from ones detected later, which the
        /// dashboard tags 'new' until the first interaction with them. Managed by the
        /// app list, not by the user; its absence is the dashboard's first observation.
        /// </summary>
        public IReadOnlyCollection<string>? KnownApps { get; set; }

        /// <summary>
        /// Services split out of a compose stack, one entry per stack, each naming the stack by its
        /// card key ('Docker:&lt;project&gt;') and listing the plain service names. Each listed
        /// service is shown as its own card (key 'Docker:&lt;project&gt;:&lt;service&gt;', titled
        /// by the service name); the stack card covers the remaining services. Persisted by
        /// the split/join endpoints, and a list for the same reason as <see cref="Apps"/>.
        /// </summary>
        public IReadOnlyCollection<AppSplitSettings>? AppSplits { get; set; }

        /// <summary>
        /// LAN discovery settings used by the on-demand "Scan LAN" action: the subnet to
        /// probe, the ports to try, and whether to also browse mDNS.
        /// </summary>
        public LanSettings? Lan { get; set; }

        /// <summary>
        /// Optional single-password authentication. The mode is explicit and the default is
        /// the closed one ('Password'), so a missing section is a door that stays shut: the
        /// settings validator fails the boot until a credential file or
        /// 'Auth:Mode: Open' is configured.
        /// </summary>
        public AuthSettings? Auth { get; set; }
    }
#pragma warning restore CA1056
}
