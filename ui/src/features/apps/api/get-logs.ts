import { http } from '@/lib/api-client';

export type Logs = {
  available: boolean;
  logs: string;
  /**
   * The read is bounded by bytes rather than lines - a line has no size, and a container that
   * redraws one status line makes that bound meaningless (#241). When this is true, older output
   * was dropped and what is here is the newest part of the log.
   */
  truncated: boolean;
};

export const getLogs = () => http.get<Logs>('/logs');

/**
 * The logs of the runtime units behind the card the given key names.
 * @param key The card key ('Docker:...', 'Kubernetes:...'); shortcuts have no logs.
 */
export const getAppLogs = (key: string) =>
  http
    .get<{ logs: string; truncated: boolean }>('/apps/logs', {
      params: { app: key },
    })
    .then((result) => ({
      available: true,
      logs: result.logs,
      truncated: result.truncated,
    }));
