import { http } from '@/lib/api-client';

export interface LanScanResult {
  found: number;
  added: number;
}

/**
 * Runs a LAN scan over the given subnet; the dashboard scans its default
 * subnet when none is given. The effective subnet is saved for the next scan.
 * Each open endpoint becomes a card of its own, named by that address and what
 * its page showed - which is recorded in the dashboard's own state file, not in
 * the settings.
 */
export const scanLan = (subnet?: string) =>
  http.post<LanScanResult>(
    '/lan/scan',
    subnet === undefined ? undefined : { subnet },
  );

/**
 * Re-fetches what one discovered service's page shows (its title and favicon) and records the new
 * answer. A discovered card is addressed by its card key - 'Lan:&lt;host&gt;:&lt;port&gt;', the endpoint
 * it opens - because that is what identifies one and what its record in the state file is keyed by.
 */
export const rescanLan = (appKey: string) =>
  http.post<void>('/lan/rescan', null, { params: { app: appKey } });
