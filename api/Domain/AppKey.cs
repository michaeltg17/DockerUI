using System.Globalization;

namespace DockerUI.Api.Domain
{
    /// <summary>
    /// The qualified identity of a dashboard card: the source it comes from plus what makes
    /// it unique within that source. This is what the settings, the API and the hub address a
    /// card by; the names it is built from (<see cref="AppDto.Name"/>,
    /// <see cref="AppDto.DisplayName"/>) stay what a person recognises and are never used to
    /// look anything up.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Grammar — the first segment is the source (an <see cref="AppSource"/> member name), the
    /// rest is fully colon-delimited for the runtime sources and verbatim for the free-text
    /// ones:
    /// </para>
    /// <list type="table">
    /// <listheader><term>key</term><description>what it names</description></listheader>
    /// <item><term><c>Docker:web-stack</c></term><description>a compose stack</description></item>
    /// <item><term><c>Docker:web-stack:nginx</c></term><description>one service split out of that stack</description></item>
    /// <item><term><c>Docker:Container:e2e-standalone</c></term><description>a container with no project</description></item>
    /// <item><term><c>Kubernetes:default:Deployment:redis</c></term><description>a workload (a standalone pod uses the <c>Pod</c> kind)</description></item>
    /// <item><term><c>Shortcut:obs</c></term><description>a manual shortcut, name taken verbatim</description></item>
    /// <item><term><c>Lan:192.168.1.5:8080</c></term><description>a discovered service, by its endpoint</description></item>
    /// </list>
    /// <para>
    /// A readable key rather than an id on purpose: it is re-derivable from the runtime (the
    /// daemon gives names; container ids change on every recreate, which would silently orphan
    /// the user's color, order and hidden settings), and a settings file or an API call with
    /// <c>Docker:web-stack</c> in it says what it means.
    /// </para>
    /// <para>
    /// Why the parts are colon-separated instead of joined with a <c>-</c> the way a split
    /// part's flat name used to be: <c>web-stack-nginx</c> is also the flat name of a project
    /// <c>web</c> with a service <c>stack-nginx</c>, which is the collision this type exists
    /// to remove. Docker names (<c>[a-zA-Z0-9_.-]+</c>) and Kubernetes names (RFC 1123) cannot
    /// contain a colon, so no runtime name can be mistaken for a separator. A shortcut name can
    /// contain anything, so it is never split: everything after <c>Shortcut:</c> is the name.
    /// </para>
    /// <para>
    /// <see cref="DockerContainerMarker"/> keeps an unproject container out of the project
    /// namespace: the daemon validates compose project names as lowercase characters, so the
    /// marker cannot be a project's name. A key is always written in the exact form these
    /// methods produce — keys are compared ordinally, and the settings validator tells an
    /// operator when a file holds anything else.
    /// </para>
    /// <para>
    /// The separator is also why a card key is never a JSON <em>property name</em> in the settings
    /// file: that file is bound through the .NET configuration system, whose path separator is the
    /// same character, so a key written as a property name arrives split in half. The per-card
    /// sections are therefore lists whose entries carry their key as a value
    /// (<see cref="DockerUI.Api.Settings.AppUserSettings.Key"/>).
    /// </para>
    /// </remarks>
    internal static class AppKey
    {
        public const char Separator = ':';

        /// <summary>
        /// The key grammar spelled out for a person fixing a settings file or an API call: the same
        /// shapes the remarks table lists, as the examples this class builds. Kept here so every
        /// message that names the grammar names it the same way.
        /// </summary>
        public const string Grammar =
            "'Docker:<project>' for a stack, 'Docker:<project>:<service>' for a service split out of one, " +
            "'Docker:Container:<container>' for a container with no project, 'Kubernetes:<namespace>:<kind>:<name>' " +
            "for a workload or pod, 'Shortcut:<name>' or 'Lan:<host>:<port>' for a saved or discovered service";

        /// <summary>
        /// The second segment of the key of a container that belongs to no compose project.
        /// Capitalised because a compose project name cannot be: the daemon validates project
        /// names as lowercase <c>[a-z0-9][a-z0-9_-]*</c>, so this marker cannot collide with one.
        /// </summary>
        public const string DockerContainerMarker = "Container";

        /// <summary>
        /// The ports a url writes without saying so, so a card for one is named by the bare address
        /// (see <see cref="NameForEndpoint"/>). <see cref="LanEndpointOf"/> resolves them from the
        /// url; these say when the resolved number is worth showing.
        /// </summary>
        const int DefaultHttpPort = 80;
        const int DefaultHttpsPort = 443;

        /// <summary>The kind of docker card a docker key names.</summary>
        internal enum DockerTargetKind
        {
            /// <summary>A compose stack: every container carrying the project's label.</summary>
            Stack,

            /// <summary>One service split out of a stack.</summary>
            Part,

            /// <summary>A container with no compose project.</summary>
            Container,
        }

        /// <summary>What a docker card key refers to: the project (with its service, for a split part) or the container.</summary>
        internal readonly record struct DockerTarget(DockerTargetKind Kind, string? Project, string? Service, string? Container);

        /// <summary>A kubernetes card key: the workload or pod, with the namespace it lives in.</summary>
        internal readonly record struct KubernetesTarget(string Namespace, string Kind, string Name);

        /// <summary>The key of a compose stack.</summary>
        public static string DockerProject(string project) => Compose(AppSource.Docker, project);

        /// <summary>The key of one service split out of a compose stack.</summary>
        public static string DockerPart(string project, string service) => Compose(AppSource.Docker, project, service);

        /// <summary>The key of a container that belongs to no compose project.</summary>
        public static string DockerContainer(string container) => Compose(AppSource.Docker, DockerContainerMarker, container);

        /// <summary>The key of a kubernetes workload or pod, addressed by namespace, kind and name.</summary>
        public static string Kubernetes(string namespaceName, string kind, string name) =>
            Compose(AppSource.Kubernetes, namespaceName, kind, name);

        /// <summary>
        /// The key of a manual shortcut. The name is appended verbatim: it is free text, so it
        /// may contain a colon (<c>Sonarr: 4K</c>) and nothing after the source segment is split.
        /// </summary>
        public static string Shortcut(string name) => Compose(AppSource.Shortcut, name);

        /// <summary>
        /// The key of a discovered service: its endpoint. A host is not a service, so the port
        /// belongs to the identity (LanScanner reports one finding per open endpoint).
        /// </summary>
        public static string Lan(string host, int port) => Compose(AppSource.Lan, host, port.ToString(CultureInfo.InvariantCulture));

        /// <summary>
        /// The (host, port) a url opens, with the scheme's default port resolved: a service on
        /// port 80 or 443 says so through its scheme, not through a number. Null when the url is
        /// not absolute or names no host.
        /// </summary>
        public static (string Host, int Port)? LanEndpointOf(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var parsed) && !string.IsNullOrEmpty(parsed.Host) && parsed.Port > 0
                ? (parsed.IdnHost, parsed.Port)
                : null;

        /// <summary>
        /// What a <c>Lan:</c> key addresses: the endpoint in its name half, which always carries the
        /// port (the discovery that made the key resolved the url's own default first). False for any
        /// other source or a key whose name half is not an endpoint.
        /// </summary>
        public static bool TryLanEndpoint(string? key, out (string Host, int Port) endpoint)
        {
            endpoint = default;

            if (!TrySource(key, out var source) || source != AppSource.Lan || key is null)
                return false;

            var name = NameHalf(key);
            var separator = name.LastIndexOf(Separator, StringComparison.Ordinal);

            if (separator <= 0 || separator == name.Length - 1 || !int.TryParse(name[(separator + 1)..], out var port) || port <= 0)
                return false;

            endpoint = (name[..separator], port);
            return true;
        }

        /// <summary>Whether the value carries a known source segment, i.e. whether it is qualified at all.</summary>
        public static bool IsQualified(string? value) => TrySource(value, out _);

        /// <summary>
        /// Whether the value follows the complete key grammar: a qualified Docker, Kubernetes or LAN key
        /// through its source-specific parser, or a shortcut whose name after the source colon is verbatim.
        /// </summary>
        public static bool IsCardKey(string? value) =>
            value is not null && TrySource(value, out var source) &&
            source switch
            {
                AppSource.Docker => TryDockerTarget(value, out _),
                AppSource.Kubernetes => TryKubernetesTarget(value, out _),
                AppSource.Shortcut => true,
                AppSource.Lan => TryLanEndpoint(value, out _),
                _ => false,
            };

        /// <summary>
        /// The source segment of a key, without interpreting what follows it. A value with no
        /// separator is a bare name - the shape this class replaces - and one whose name half is
        /// empty names nothing, so neither is a key.
        /// </summary>
        public static bool TrySource(string? value, out AppSource source)
        {
            source = default;

            var separator = value is null ? -1 : value.IndexOf(Separator, StringComparison.Ordinal);

            return separator > 0
                && separator < value!.Length - 1
                && Enum.TryParse(value.AsSpan(0, separator), ignoreCase: false, out source);
        }

        /// <summary>What a <c>Docker:</c> key refers to; false for any other source or a malformed key.</summary>
        internal static bool TryDockerTarget(string? value, out DockerTarget target)
        {
            target = default;

            if (!TrySource(value, out var source) || source != AppSource.Docker || value is null)
                return false;

            var rest = NameHalf(value);

            if (rest.StartsWith(DockerContainerMarker + Separator, StringComparison.Ordinal))
            {
                var container = rest[(DockerContainerMarker.Length + 1)..];

                if (container.Length == 0 || container.Contains(Separator, StringComparison.Ordinal))
                    return false;

                target = new DockerTarget(DockerTargetKind.Container, null, null, container);
                return true;
            }

            var parts = rest.Split(Separator);

            if (parts.Length == 1 && parts[0].Length > 0)
            {
                target = new DockerTarget(DockerTargetKind.Stack, parts[0], null, null);
                return true;
            }

            if (parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0)
            {
                target = new DockerTarget(DockerTargetKind.Part, parts[0], parts[1], null);
                return true;
            }

            return false;
        }

        /// <summary>What a <c>Kubernetes:</c> key refers to; false for any other source or a malformed key.</summary>
        internal static bool TryKubernetesTarget(string? value, out KubernetesTarget target)
        {
            target = default;

            if (!TrySource(value, out var source) || source != AppSource.Kubernetes || value is null)
                return false;

            var parts = NameHalf(value).Split(Separator);

            if (parts.Length != 3 || parts.Any(part => part.Length == 0))
                return false;

            target = new KubernetesTarget(parts[0], parts[1], parts[2]);
            return true;
        }

        /// <summary>
        /// The name a card of this key shows when the user has set no override: the runtime's own
        /// name (for a split part the service name, as its card title reads), the shortcut's name,
        /// or the endpoint form for a discovered card. Null for a key that is not a key.
        /// </summary>
        public static string? DefaultNameOf(string? key) =>
            key is not null && TrySource(key, out var source)
                ? source switch
                {
                    AppSource.Shortcut => NameHalf(key),
                    AppSource.Lan => TryLanEndpoint(key, out var endpoint) ? NameForEndpoint(endpoint.Host, endpoint.Port) : NameHalf(key),
                    AppSource.Kubernetes => TryKubernetesTarget(key, out var workload) ? workload.Name : null,
                    AppSource.Docker => TryDockerTarget(key, out var docker) ? NameOfDockerTarget(docker) : null,
                    _ => null,
                }
                : null;

        /// <summary>
        /// The name a discovered endpoint's card shows: the address, plus the port when the url
        /// would not say it anyway. Ports 80 and 443 are their scheme's own port and carry no
        /// information, so a card for one is named by the bare address - exactly how its url reads.
        /// </summary>
        static string NameForEndpoint(string host, int port) => port switch
        {
            DefaultHttpPort or DefaultHttpsPort => host,
            _ => $"{host}:{port}",
        };

        static string? NameOfDockerTarget(DockerTarget docker) => docker.Kind switch
        {
            DockerTargetKind.Part => docker.Service,
            DockerTargetKind.Container => docker.Container,
            DockerTargetKind.Stack => docker.Project,
            _ => null,
        };

        /// <summary>Everything after the source segment's colon - the name half of a key whose source is known.</summary>
        static string NameHalf(string key) => key[(key.IndexOf(Separator, StringComparison.Ordinal) + 1)..];

        static string Compose(AppSource source, params string[] parts) =>
            string.Join(Separator, [source.ToString(), .. parts]);
    }
}
