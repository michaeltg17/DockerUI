using System.Net;
using Api.Domain;
using Api.Exceptions;
using Api.Features.Apps;
using Api.Features.Lan.Models;
using Api.Features.Settings;
using Api.Features.Shortcuts;
using Api.Settings;
using Microsoft.Extensions.Options;

namespace Api.Features.Lan
{
    /// <summary>
    /// Coordinates a LAN scan: discovers services and records what each endpoint showed (url, page
    /// title, favicon) in the dashboard's own state file, so the cards carry a real name and icon.
    /// One card per open endpoint (host, port), not one per host, and the card's key is that endpoint
    /// - <c>Lan:&lt;host&gt;:&lt;port&gt;</c>, the grammar is on <see cref="AppKey"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A finding is skipped when something already surfaces its address: a runtime app that exposes it
    /// (the dashboard base host plus a published port in docker, or a NodePort in kubernetes), or a
    /// shortcut the operator saved that opens it. What the operator chooses about a discovered card -
    /// hiding it, naming it, where it sits in the order - is not written here at all: those are the
    /// per-card settings of any other card, keyed by the same key, and <see cref="AppService"/> merges
    /// them with this record when it builds the cards.
    /// </para>
    /// <para>
    /// That is also why an endpoint the runtime started showing itself has its discovered card
    /// dropped: it is the same service, and the runtime's card is the one with live state and actions.
    /// </para>
    /// </remarks>
    internal sealed class LanService(
        LanScanner scanner,
        LanEnricher enricher,
        AppService appService,
        ShortcutService shortcuts,
        AppStateStore appStateStore,
        SettingsStore settingsStore,
        IOptionsMonitor<DockerUISettings> settings)
    {
        /// <summary>The most common home LAN, scanned when the request carries no subnet.</summary>
        const string DefaultSubnet = "192.168.1.0/24";

        public async Task<LanScanResult> ScanAndAddAsync(string? subnet, CancellationToken cancellationToken)
        {
            // The dialog sends the subnet it scanned (the saved one, a user-edited one, or
            // the default when left empty). The effective value is saved, so the setting —
            // and the dialog's next prefill — show what the user actually used.
            var effectiveSubnet = string.IsNullOrWhiteSpace(subnet) ? DefaultSubnet : subnet.Trim();

            if (!IPNetwork.TryParse(effectiveSubnet, out _))
                throw new BadHttpRequestException($"The subnet '{effectiveSubnet}' is not a valid CIDR range, e.g. '{DefaultSubnet}'.");

            settingsStore.SaveLanSubnet(effectiveSubnet);

            // The scan uses the effective subnet explicitly: the save's configuration
            // reload may not be visible through the monitor yet, and the scan must not
            // wait for it.
            var lanSettings = (settings.CurrentValue.Lan ?? new LanSettings()) with { Subnet = effectiveSubnet };
            var findings = await scanner.ScanAsync(lanSettings, cancellationToken);
            var runtimeAddresses = await appService.GetReachableAddressesAsync(cancellationToken);

            // A shortcut can point at a host under a name the user chose, so the scan also collects
            // the endpoints the operator's shortcuts already open: an address that is already one card
            // away must not get a second, ip-named one.
            var shortcutEndpoints = new HashSet<(string Host, int Port)>();

            foreach (var shortcut in shortcuts.GetAll())
                if (AppKey.LanEndpointOf(shortcut.Url) is { } shortcutEndpoint)
                    shortcutEndpoints.Add(shortcutEndpoint);

            var known = appStateStore
                .LanCards
                .Where(card => !string.IsNullOrWhiteSpace(card.Key))
                .ToDictionary(card => card.Key!, StringComparer.Ordinal);

            var targets = new List<ObservedLanCard>();
            var dropped = new List<string>();
            var added = 0;

            foreach (var finding in findings)
            {
                if (AppKey.LanEndpointOf(finding.Url) is not { } endpoint)
                    continue;

                var cardKey = AppKey.Lan(endpoint.Host, endpoint.Port);
                known.TryGetValue(cardKey, out var previous);

                // Something already shows this service as a card: a runtime app exposes the endpoint,
                // or the operator saved a shortcut that opens it. A second card named by its address
                // would be noise, and the one that exists can say more about the service, so any
                // discovered card for it goes away - and comes back if the shortcut is deleted.
                if (runtimeAddresses.Contains(endpoint) || shortcutEndpoints.Contains(endpoint))
                {
                    if (previous is not null)
                        dropped.Add(cardKey);

                    continue;
                }

                targets.Add(new ObservedLanCard { Key = cardKey, Url = finding.Url });
                added += previous is null ? 1 : 0;
            }

            await EnrichAsync(targets, known, cancellationToken);
            appStateStore.SaveLanScan(targets, dropped);

            return new LanScanResult(findings.Count, added);
        }

        /// <summary>
        /// Re-fetches what one discovered card's endpoint shows - its title and icon - and records the
        /// new answer. 404s for a card the dashboard never discovered.
        /// </summary>
        public async Task RescanAsync(string cardKey, CancellationToken cancellationToken)
        {
            if (appStateStore.FindLanCard(cardKey) is not { Url.Length: > 0 } observed)
                throw new AppNotFoundException(cardKey);

            var targets = new List<ObservedLanCard> { new() { Key = cardKey, Url = observed.Url } };
            var previous = new Dictionary<string, ObservedLanCard>(StringComparer.Ordinal) { [cardKey] = observed };

            await EnrichAsync(targets, previous, cancellationToken);
            appStateStore.SaveLanScan(targets, removedKeys: []);
        }

        /// <summary>
        /// Fetches each endpoint's page title and icon in parallel and fills the records in place.
        /// A page that answers without a title or an icon this time keeps what an earlier visit found:
        /// the enrichment is a bonus on the card, not a record of one failed request.
        /// </summary>
        async Task EnrichAsync(
            List<ObservedLanCard> targets,
            Dictionary<string, ObservedLanCard> previous,
            CancellationToken cancellationToken)
        {
            if (targets.Count == 0)
                return;

            var enrichments = await Task.WhenAll(targets.Select(target => enricher.FetchAsync(new Uri(target.Url!), cancellationToken)));

            for (var index = 0; index < targets.Count; index++)
            {
                var target = targets[index];
                var enrichment = enrichments[index];
                previous.TryGetValue(target.Key!, out var before);

                targets[index] = target with
                {
                    Title = enrichment.Title ?? before?.Title,
                    Icon = enrichment.IconDataUri ?? before?.Icon,
                };
            }
        }
    }
}
