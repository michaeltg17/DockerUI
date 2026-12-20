import { http } from '@/lib/api-client';

export type Settings = {
  name: string;
  /** The compose project the dashboard itself runs in, or null when not in a container. */
  self: string | null;
  /**
   * The version this build was compiled with - the release version, or `<version>-beta.N`
   * for a beta image. The dashboard menu shows it so a beta pin can be verified in the UI.
   */
  version: string;
  /** The LAN scan settings; the scan dialog prefills its field with the saved subnet. */
  lan?: { subnet?: string | null } | null;
};

export const getSettings = () => http.get<Settings>('/settings');

export const setDashboardName = (name: string) =>
  http.put('/settings/name', { name });
