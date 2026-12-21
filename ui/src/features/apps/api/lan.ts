import { http } from '@/lib/api-client';

import type { LanScanSnapshot } from '../types';

export interface LanPortRange {
  from: number;
  to: number;
}

/** The rows a scan verb wrote cards for, and whether those cards are hidden. */
export interface LanCardsResult {
  keys: string[];
  hidden: boolean;
}

/**
 * Reads the scan this dashboard is running, or the last one it finished: its stage, its counts and the
 * endpoints it reached. A dialog that was closed and reopened reads the same scan it started.
 */
export const getLanScan = () => http.get<LanScanSnapshot>('/lan/scan');

/**
 * Starts a scan over a subnet and port range. An empty subnet scans the default /24 and an empty range
 * scans every port; neither is written back to the settings, so the dialog keeps showing the subnet its
 * operator saved. Answers 409 while a scan runs - one scan at a time on one network.
 */
export const startLanScan = (subnet: string, ports: LanPortRange | null) =>
  http.post<LanScanSnapshot>(
    '/lan/scan',
    { subnet, ports },
    { silentError: true },
  );

/** Stops a running scan where it stands; what it already reached stays in its list. */
export const cancelLanScan = () =>
  http.post<LanScanSnapshot>('/lan/scan/cancel');

/**
 * Turns the selected rows of a scan's list into cards - hidden when that is what was asked, which is
 * how a service that answers on the network and is not wanted on the dashboard stays out of the grid.
 * Rows are addressed by the key of the card each one becomes ('Lan:&lt;host&gt;:&lt;port&gt;').
 */
export const writeLanCards = (keys: string[], hidden: boolean) =>
  http.post<LanCardsResult>('/lan/scan/add', { keys, hidden });

/**
 * Re-fetches what one discovered service's page shows (its title and favicon) and records the new
 * answer. A discovered card is addressed by its card key - 'Lan:&lt;host&gt;:&lt;port&gt;', the endpoint
 * it opens - because that is what identifies one and what its record in the state file is keyed by.
 */
export const rescanLan = (appKey: string) =>
  http.post<void>('/lan/rescan', null, { params: { app: appKey } });
