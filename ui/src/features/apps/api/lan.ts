import { http } from '@/lib/api-client';

export interface LanScanResult {
  found: number;
  added: number;
}

/**
 * Runs a LAN scan over the given subnet; the dashboard scans its default
 * subnet when none is given. The effective subnet is saved for the next scan.
 * Each open endpoint becomes its own saved service, named by that address.
 */
export const scanLan = (subnet?: string) =>
  http.post<LanScanResult>(
    '/lan/scan',
    subnet === undefined ? undefined : { subnet },
  );

/**
 * Probes the saved service with the given shortcut name again and updates its url.
 * A saved service is addressed by its shortcut name: that is what identifies one.
 */
export const rescanLan = (name: string) =>
  http.post<void>('/lan/rescan', null, { params: { name } });
