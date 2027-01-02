import { http } from '@/lib/api-client';

import type { App } from '../types';

/** The apps the user has hidden, in the shape the dashboard renders them. */
export const getHiddenApps = () => http.get<App[]>('/apps/hidden');

/**
 * Show or hide the card the given key names (a card's settings are keyed by card key).
 * The key travels as a query value because it contains ':'; the flag stays in the body.
 */
export const setAppVisibility = (key: string, hidden: boolean) =>
  http.put<void>('/apps/visibility', { hidden }, { params: { app: key } });
