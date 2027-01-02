import { http } from '@/lib/api-client';

import type { App } from '../types';

type AppAction = 'start' | 'stop' | 'restart';

// A card is addressed by its key, which contains ':' (and, for a shortcut, anything
// at all), so it travels as a query value rather than a path segment.
const performAction = (action: AppAction, key: string) =>
  http.post<App>(`/apps/${action}`, null, { params: { app: key } });

export const startApp = (key: string) => performAction('start', key);

export const stopApp = (key: string) => performAction('stop', key);

export const restartApp = (key: string) => performAction('restart', key);
