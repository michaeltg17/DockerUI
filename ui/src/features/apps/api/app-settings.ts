import { http } from '@/lib/api-client';

export interface AppSettings {
  /** Display name override; empty, or the card's own name, clears it. */
  displayName: string;
  /**
   * Icon override: a path shows that icon, empty is an explicit 'no icon', and null removes the
   * override so the card follows the icon the dashboard resolves for it.
   */
  icon: string | null;
  /** Url override; empty or null removes it and the card opens what the runtime resolves. */
  url: string | null;
}

/**
 * Persist the display name, icon, and url overrides of the card the given key names. A member
 * carried as null removes that override (the api reads this body as a JSON merge patch), so a form
 * the user did not change leaves the settings file as it found it.
 */
export const setAppSettings = (key: string, settings: AppSettings) =>
  http.put<void>('/apps/settings', settings, { params: { app: key } });
