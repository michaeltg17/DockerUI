import { http } from '@/lib/api-client';

export type Logs = {
  available: boolean;
  logs: string;
};

export const getLogs = () => http.get<Logs>('/logs');

/**
 * The logs of the runtime units behind the card the given key names.
 * @param key The card key ('Docker:...', 'Kubernetes:...'); shortcuts have no logs.
 */
export const getAppLogs = (key: string) =>
  http
    .get<{ logs: string }>('/apps/logs', { params: { app: key } })
    .then((result) => ({ available: true, logs: result.logs }));
