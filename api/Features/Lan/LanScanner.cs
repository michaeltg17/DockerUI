using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Channels;
using DockerUI.Api.Features.Lan.Models;
using DockerUI.Api.Settings;
using Haukcode.Mdns;

namespace DockerUI.Api.Features.Lan
{
    /// <summary>
    /// Discovers services on the LAN: asks which addresses are there at all, then sweeps the ports of
    /// those, plus an mDNS browse for advertised web services. One finding per open endpoint
    /// (host, port): a host running several services yields several findings. One per host was the old
    /// shape, and it hid everything else on the machine — on a single-node cluster where every app is
    /// bound to the node, the first port in the list was the only card.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two passes, in that order, because the second one is the expensive one. Every port of every
    /// address of a /24 is 16.6M connects - three quarters of an hour - while the addresses that answer
    /// at all are usually a handful of its 254. The liveness pass is what makes a whole range
    /// something a person can ask for: measured over a bridge network, 254 addresses answered or timed
    /// out in 27 s (three tries each, 50 at a time), and the ports of the two that answered were
    /// swept - 131k connects - in 14.5 s at 200 in flight, about 9k probes a second.
    /// </para>
    /// <para>
    /// ARP is not the cheaper 'who is there': a container on a bridge network is not on the LAN's link
    /// segment, the same reason <see cref="ResolveNetwork"/> refuses to guess a container's LAN.
    /// </para>
    /// <para>
    /// Connects only, never raw sockets: an effective <c>CAP_NET_RAW</c> is not something this image has
    /// (it runs as uid 1000), and a SYN scan without it found 1 of 12 known ports.
    /// </para>
    /// </remarks>
    internal sealed partial class LanScanner(ILogger<LanScanner> logger)
    {
        const int LivenessConcurrency = 128;

        // An address that is there answers the first echo in milliseconds; the extra tries are for the
        // ones that answer late (one host on a real LAN answered nothing to the first echo and served
        // 445 and 3389). Measured on a bridge network: the live addresses answered the first try, every
        // unassigned one waited out the whole timeout - which is why the timeout is short and the tries
        // few rather than the other way round, and why this pass runs many addresses at once. A /24 with
        // these numbers is seconds.
        const int LivenessTries = 3;
        const int LivenessTimeoutMs = 700;

        // Connects in flight during the port sweep. Measured: accurate discovery at about 9k probes a
        // second with 200 in flight; pushing far past that is where services started being lost.
        const int ProbeConcurrency = 200;

        const int MdnsBrowseMs = 3000;

        /// <summary>How far ahead of the reader a scan may run before its workers wait for it.</summary>
        const int FindingQueueCapacity = 64;

        const int EchoRequestBytes = 16;
        const int ReplyBufferBytes = 64;

        /// <summary>
        /// The ports a url writes without saying so: a finding on one gets a url with no port in it,
        /// exactly as the address reads in a browser. (Naming the card the same way is the key's
        /// business - AppKey.DefaultNameOf.)
        /// </summary>
        const int DefaultHttpPort = 80;
        const int DefaultHttpsPort = 443;

        /// <summary>
        /// Swept before every other port, for every live host rather than exhaustively for one. A wide
        /// range takes minutes, and the endpoints worth seeing sit on these ports more often than
        /// anywhere else, so the list an operator reads is useful within its first seconds.
        /// </summary>
        static readonly int[] PopularPorts =
            [80, 443, 22, 445, 3389, 8080, 8443, 3000, 5000, 8000, 8123, 8888, 9000, 9090, 5173, 32400, 4200, 8096, 1337];

        /// <summary>
        /// The ports that usually hold a service nobody opens in a browser - a file share, a remote
        /// desktop, a database, a message bus - and are worth finding all the same. They come early in the
        /// order because that is what a NAS or a backup box answers, not because they are web.
        /// </summary>
        static readonly int[] PlumbingPorts =
            [139, 135, 548, 631, 873, 1080, 1433, 1883, 2049, 3306, 5432, 6379, 27017, 11211, 5900, 5353, 1900, 161, 389, 143];

        static readonly string[] MdnsServiceTypes = ["_http._tcp", "_https._tcp"];

        /// <summary>
        /// Runs one scan. Every open endpoint goes to <paramref name="onEndpoint"/> as it is reached, and
        /// every count to <paramref name="onProgress"/> as it changes; nothing is collected and returned at
        /// the end, because a wide scan is minutes long and a list that only appears at the end of it is a
        /// list nobody waits for. How often either is sent is the caller's to decide: the scan counts
        /// exactly, and a /16 counts ten million times.
        /// </summary>
        public async Task ScanAsync(
            LanScanOptions options,
            LanSettings settings,
            Func<LanScanProgress, Task> onProgress,
            Func<LanFinding, Task> onEndpoint,
            CancellationToken cancellationToken)
        {
            var network = ResolveNetwork(options.Subnet);

            if (network.PrefixLength < LanScanOptions.WidestSubnetPrefix)
                throw new InvalidOperationException($"The subnet '{network}' is wider than /{LanScanOptions.WidestSubnetPrefix}; not scanning it.");

            var (hosts, hostsSkipped) = EnumerateHosts(network, ParseExcludes(settings.Excludes), GetOwnAddresses());
            using var progress = new LanScanProgressReporter(hosts.Count, hostsSkipped, onProgress);
            await progress.ReportAsync();

            // One reader of findings, so the callback sees one endpoint at a time even though the
            // workers that found them do not. Bounded, because a scan that finds faster than the reader
            // works must not grow without limit.
            var findings = Channel.CreateBounded<LanFinding>(FindingQueueCapacity);
            var reading = Task.Run(async () =>
            {
                await foreach (var finding in findings.Reader.ReadAllAsync(cancellationToken))
                    await onEndpoint(finding);
            }, cancellationToken);

            var advertised = settings.Mdns
                ? BrowseMdnsAsync(cancellationToken)
                : Task.FromResult<IReadOnlyList<LanFinding>>([]);

            var live = await FindLiveHostsAsync(hosts, progress, cancellationToken);
            await progress.EnterPortPassAsync(live.Count, options.PortCount);

            await SweepPortsAsync(live, options, settings, findings.Writer, progress, cancellationToken);

            // The mDNS browse has been running alongside both passes. Its answers are written last:
            // they name services the TCP sweep usually reaches too, and a row the operator waits for is
            // worth more than a duplicate avoided.
            foreach (var finding in await advertised)
                await findings.Writer.WriteAsync(finding, cancellationToken);

            findings.Writer.Complete();
            await reading;

            await progress.ReportAsync();
        }

        /// <summary>The first pass: which addresses answer at all.</summary>
        /// <remarks>
        /// <para>
        /// An ICMP echo over an unprivileged datagram socket, not <see cref="Ping"/>: that class asks
        /// for the system's <c>ping</c> program, which the runtime image does not have, so wherever this
        /// actually runs it answers <see cref="PlatformNotSupportedException"/>. A
        /// <c>SOCK_DGRAM</c>/ICMP socket needs no capability on a host that allows unprivileged echo
        /// sockets - measured: allowed for uid 1000 on a Docker bridge network, refused with
        /// <c>EACCES</c> under <c>--network host</c> on this same machine.
        /// </para>
        /// <para>
        /// Where the socket cannot be made at all, the pass is abandoned and every address goes on to
        /// the port sweep: the slower scan, but still the right answer. A pass that reached nobody would
        /// otherwise mean a scan that found nothing, and 'nobody is home' and 'nothing could be asked'
        /// look identical in a result.
        /// </para>
        /// </remarks>
        async Task<IReadOnlyList<IPAddress>> FindLiveHostsAsync(
            IReadOnlyList<IPAddress> hosts,
            LanScanProgressReporter progress,
            CancellationToken cancellationToken)
        {
            var live = new List<IPAddress>();
            var gate = new object();
            var echoRefused = false;

            using var throttle = new SemaphoreSlim(LivenessConcurrency);

            var attempts = hosts.Select(async host =>
            {
                await throttle.WaitAsync(cancellationToken);

                try
                {
                    var answer = await IsLiveAsync(host, cancellationToken);

                    lock (gate)
                    {
                        // Every address is treated as live once one ask was refused outright: the pass
                        // cannot tell anything about any of them after that.
                        if (answer || echoRefused)
                        {
                            live.Add(host);
                            progress.HostAlive();
                        }
                    }
                }
                catch (SocketException exception) when (
                    exception.SocketErrorCode is SocketError.AccessDenied or SocketError.OperationNotSupported or SocketError.ProtocolNotSupported)
                {
                    lock (gate)
                        echoRefused = true;
                }
                finally
                {
                    progress.HostChecked();
                }
            }).ToList();

            await Task.WhenAll(attempts);

            if (live.Count == 0 && hosts.Count > 0)
            {
                LogNoAddressAnswered(logger, hosts.Count);
                return hosts;
            }

            return live;
        }

        /// <summary>One address, a few echo requests: is there anything there to open a port on?</summary>
        static async Task<bool> IsLiveAsync(IPAddress host, CancellationToken cancellationToken)
        {
            // Made outside the tries on purpose: a socket this platform will not make at all is not a
            // timeout, and the caller has to be able to tell the two apart.
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Icmp);

            for (var tryNumber = 1; tryNumber <= LivenessTries; tryNumber++)
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(LivenessTimeoutMs);

                    await socket.SendToAsync(new ArraySegment<byte>(EchoRequest(tryNumber)), new IPEndPoint(host, 0), timeout.Token);
                    var reply = new byte[ReplyBufferBytes];

                    // Any echo that comes back answers the question. What a platform leaves in front of
                    // the ICMP header differs, so the bytes are not read for more than their arrival.
                    if (await socket.ReceiveAsync(new ArraySegment<byte>(reply), SocketFlags.None, timeout.Token) > 0)
                        return true;
                }
                catch (SocketException exception) when (
                    exception.SocketErrorCode is SocketError.HostUnreachable or SocketError.NetworkUnreachable)
                {
                    return false;
                }
                catch (Exception exception) when (exception is OperationCanceledException or SocketException)
                {
                    // Timed out, or this try's send failed: the next try answers, and the last try's
                    // failure is what speaks for the address.
                }
            }

            return false;
        }

        /// <summary>An ICMP echo request: type 8, code 0, an id and sequence, and the checksum of those bytes.</summary>
        static byte[] EchoRequest(int sequence)
        {
            var request = new byte[EchoRequestBytes];
            request[0] = 8;
            request[4] = 0x44; // 'D','I' as the identifier: recognisable in a capture, nothing else.
            request[5] = 0x49;
            request[6] = (byte)(sequence >> 8);
            request[7] = (byte)sequence;

            var checksum = Checksum(request);
            request[10] = (byte)(checksum >> 8);
            request[11] = (byte)checksum;

            return request;
        }

        static ushort Checksum(ReadOnlySpan<byte> bytes)
        {
            var sum = 0;

            for (var index = 0; index + 1 < bytes.Length; index += 2)
                sum += (bytes[index] << 8) | bytes[index + 1];

            if (bytes.Length % 2 != 0)
                sum += bytes[^1] << 8;

            while ((sum >> 16) != 0)
                sum = (sum & 0xFFFF) + (sum >> 16);

            return (ushort)(~sum & 0xFFFF);
        }

        /// <summary>
        /// The second pass: every port of every address that answered. One queue taken by many workers,
        /// and the queue walks the live hosts for one port before moving to the next - round-robin
        /// rather than one host finished before the next starts, which is what left half a subnet
        /// unscanned when a scan was cut short.
        /// </summary>
        async Task SweepPortsAsync(
            IReadOnlyList<IPAddress> hosts,
            LanScanOptions options,
            LanSettings settings,
            ChannelWriter<LanFinding> findings,
            LanScanProgressReporter progress,
            CancellationToken cancellationToken)
        {
            if (hosts.Count == 0)
                return;

            var portOrder = PortOrder(options);
            var timeout = TimeSpan.FromMilliseconds(settings.ProbeTimeoutMs);
            var total = (long)portOrder.Length * hosts.Count;
            var next = -1L;

            async Task WorkerAsync()
            {
                while (true)
                {
                    var index = Interlocked.Increment(ref next);

                    if (index >= total)
                        return;

                    var host = hosts[(int)(index % hosts.Count)];
                    var port = portOrder[(int)(index / hosts.Count)];

                    if (await ProbePortAsync(host, port, timeout, cancellationToken))
                    {
                        progress.EndpointFound();
                        await findings.WriteAsync(new LanFinding(BuildUrl(host, port)), cancellationToken);
                    }

                    progress.ProbeCompleted();
                }
            }

            var workers = Enumerable
                .Range(0, Math.Min(ProbeConcurrency, hosts.Count))
                .Select(_ => Task.Run(WorkerAsync, cancellationToken))
                .ToArray();

            await Task.WhenAll(workers);
        }

        /// <summary>
        /// The ports to sweep, in the order to sweep them in: the range as asked for when the range is
        /// narrow, and otherwise the ports that usually hold something a person wants to open - first the
        /// web ones, then the machine plumbing - before the rest of the range in order.
        /// </summary>
        /// <remarks>
        /// The result is always a permutation of the range, so a caller can count the probes it will make
        /// from the range alone. A wide range's order is what makes a scan stopped part way through leave a
        /// list of the likely services rather than an arbitrary prefix of the range; a narrow one is swept
        /// as it was asked for, because a person who typed 8123-8130 wants every port in it.
        /// </remarks>
        static int[] PortOrder(LanScanOptions options)
        {
            var requested = new int[options.PortCount];

            for (var index = 0; index < options.PortCount; index++)
                requested[index] = options.PortFrom + index;

            // A narrow range is asked for, so it is swept as it was asked for - a person who typed
            // 8123-8130 wants every port in it, not the ones that happen to be common.
            if (options.PortCount <= PopularPorts.Length)
                return requested;

            var preferred = new List<int>(options.PortCount);
            var taken = new HashSet<int>();

            foreach (var port in PopularPorts.Concat(PlumbingPorts))
                if (port >= options.PortFrom && port <= options.PortTo && taken.Add(port))
                    preferred.Add(port);

            foreach (var port in requested)
                if (taken.Add(port))
                    preferred.Add(port);

            return [.. preferred];
        }

        async Task<IReadOnlyList<LanFinding>> BrowseMdnsAsync(CancellationToken cancellationToken)
        {
            var findings = new List<LanFinding>();
            var browsers = new List<MdnsBrowser>();

            try
            {
                foreach (var type in MdnsServiceTypes)
                    browsers.Add(new MdnsBrowser(type));

                foreach (var browser in browsers)
                    browser.Start();

                await Task.Delay(MdnsBrowseMs, cancellationToken);

                foreach (var browser in browsers)
                {
                    foreach (var service in browser.CurrentServices())
                    {
                        if (service.Address is { } address && service.Port > 0)
                            findings.Add(new LanFinding(BuildUrl(address, service.Port)));
                    }
                }
            }
#pragma warning disable CA1031 // No multicast-capable interface (sandboxes, docker bridges) or a transient error: the subnet scan is the answer, mDNS is the extra.
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogMdnsSkipped(logger, exception.Message);
            }
#pragma warning restore CA1031
            finally
            {
                foreach (var browser in browsers)
                    await browser.DisposeAsync();
            }

            return findings;
        }

        static IPNetwork ResolveNetwork(string? subnet)
        {
            if (!string.IsNullOrWhiteSpace(subnet))
                return IPNetwork.Parse(subnet);

            if (OperatingSystem.IsLinux() && IsRunningInContainer())
            {
                // Inside a container the only "LAN" interface is the bridge the container sits
                // on, so auto-detection would scan the Docker network (finding the host gateway
                // and its published ports) instead of the LAN the user means.
                throw new InvalidOperationException(
                    "DockerUI is running in a container, so its LAN cannot be detected automatically; set 'DockerUI:Lan:Subnet' to the LAN's CIDR, e.g. '192.168.1.0/24'.");
            }

            var local = NetworkInterface
                .GetAllNetworkInterfaces()
                .Where(nic => nic.OperationalStatus == OperationalStatus.Up &&
                    (nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                     nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211))
                .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
                .FirstOrDefault(unicast => unicast.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(unicast.Address))
                ?? throw new InvalidOperationException("No LAN interface with an IPv4 address was found; set 'DockerUI:Lan:Subnet' explicitly, e.g. '192.168.1.0/24'.");

            return new IPNetwork(MaskNetwork(local.Address, local.PrefixLength), local.PrefixLength);
        }

        /// <summary>
        /// The addresses a scan tries, and how many of the range it left out on purpose (the network
        /// and broadcast addresses, this machine's own addresses, an excluded range) so a scan can say
        /// what its counts do not cover.
        /// </summary>
        static (IReadOnlyList<IPAddress> Hosts, int Skipped) EnumerateHosts(
            IPNetwork network,
            IReadOnlyList<IPNetwork> excludes,
            List<IPAddress> ownAddresses)
        {
            var hosts = new List<IPAddress>();
            var baseBytes = network.BaseAddress.GetAddressBytes();

            if (baseBytes.Length != 4)
                return (hosts, 0);

            var baseValue = ((uint)baseBytes[0] << 24) | ((uint)baseBytes[1] << 16) | ((uint)baseBytes[2] << 8) | baseBytes[3];
            var count = 1u << (32 - network.PrefixLength);
            var start = count > 2 ? 1u : 0u; // skip the network address
            var end = count > 2 ? count - 1u : count; // skip the broadcast address
            var considered = 0;

            for (var offset = start; offset < end; offset++)
            {
                considered++;
                var value = baseValue + offset;
                var address = new IPAddress([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);

                if (ownAddresses.Contains(address) || excludes.Any(exclude => exclude.Contains(address)))
                    continue;

                hosts.Add(address);
            }

            return (hosts, considered - hosts.Count);
        }

        static async Task<bool> ProbePortAsync(IPAddress host, int port, TimeSpan timeout, CancellationToken cancellationToken)
        {
            var endpoint = new IPEndPoint(host, port);
            using var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);

            try
            {
                var connectTask = socket.ConnectAsync(endpoint, cancellationToken).AsTask();
                var completed = await Task.WhenAny(connectTask, Task.Delay(timeout, cancellationToken));

                if (completed != connectTask)
                    return false;

                await connectTask;

                return socket.Connected;
            }
            catch (SocketException)
            {
                return false;
            }
        }

        static List<IPNetwork> ParseExcludes(string[]? excludes)
        {
            var networks = new List<IPNetwork>();

            if (excludes is not null)
            {
                foreach (var exclude in excludes.Where(value => !string.IsNullOrWhiteSpace(value)))
                    if (IPNetwork.TryParse(exclude, out var network))
                        networks.Add(network);
            }

            return networks;
        }

        static List<IPAddress> GetOwnAddresses()
        {
            var addresses = new List<IPAddress>();

#pragma warning disable CA1031 // Interface enumeration can fail in some environments; degrade to no self-exclusion.
            try
            {
                foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (networkInterface.OperationalStatus != OperationalStatus.Up)
                        continue;

                    foreach (var unicast in networkInterface.GetIPProperties().UnicastAddresses)
                    {
                        if (unicast.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(unicast.Address))
                            addresses.Add(unicast.Address);
                    }
                }
            }
            catch
            {
            }
#pragma warning restore CA1031

            return addresses;
        }

        static IPAddress MaskNetwork(IPAddress address, int prefixLength)
        {
            var bytes = address.GetAddressBytes();

            for (var i = 0; i < bytes.Length; i++)
            {
                var bitsLeft = prefixLength - (i * 8);

                if (bitsLeft >= 8)
                    continue;

                if (bitsLeft <= 0)
                {
                    bytes[i] = 0;
                    continue;
                }

                bytes[i] = (byte)(bytes[i] & ((0xFF << (8 - bitsLeft)) & 0xFF));
            }

            return new IPAddress(bytes);
        }

        static bool IsRunningInContainer() =>
            File.Exists("/.dockerenv") ||
            (File.Exists("/proc/1/cgroup") &&
                File.ReadAllText("/proc/1/cgroup").Contains("docker", StringComparison.OrdinalIgnoreCase));

#pragma warning disable S5332 // The scheme follows the port that answered: 443 does become https, and a private address answering on another port has no certificate anything verifies - a scan that assumed https there would report an endpoint it cannot reach, while this names the url that is open
        static string BuildUrl(IPAddress host, int port) => port switch
        {
            DefaultHttpPort => $"http://{host}",
            DefaultHttpsPort => $"https://{host}",
            _ => $"http://{host}:{port}",
        };
#pragma warning restore S5332

        [LoggerMessage(Level = LogLevel.Information, Message = "The LAN scan reached no address of the {HostCount} it considered; sweeping the ports of every one instead.")]
        private static partial void LogNoAddressAnswered(ILogger logger, int hostCount);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Skipping the mDNS browse: {Message}.")]
        private static partial void LogMdnsSkipped(ILogger logger, string message);
    }
}
