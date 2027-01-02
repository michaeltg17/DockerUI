import { http } from '@/lib/api-client';

/**
 * What a card's dialog can choose about the card. Every member is optional because the api reads this
 * body as a JSON merge patch: a member that is left out is not touched, a value writes the override,
 * and null removes it — which is how a card gets back what it does not override.
 */
export interface AppSettings {
  /** Display name override; empty, or the card's own name, clears it. */
  displayName?: string;
  /**
   * Icon override: a path shows that icon, empty is an explicit 'no icon', and null removes the
   * override so the card follows the icon the dashboard resolves for it.
   */
  icon?: string | null;
  /** Url override; empty or null removes it and the card opens what the runtime resolves. */
  url?: string | null;
  /**
   * Color override: a hue (degrees on the color wheel) is the operator's own choice; null removes the
   * override and the card takes the color the dashboard derives from its identity.
   */
  color?: number | null;
}

/**
 * Persist what the given card's dialog chose. A member carried as null removes that override, and a
 * member the form did not change is left out, so the settings file stays as the form found it.
 */
export const setAppSettings = (key: string, settings: AppSettings) =>
  http.put<void>('/apps/settings', settings, { params: { app: key } });
