import { http } from '@/lib/api-client';

/**
 * Splits the given services out of the stack the given key names
 * ('Docker:<project>') into cards of their own.
 */
export const splitApp = (key: string, services: string[]) =>
  http.post<void>('/apps/split', { services }, { params: { app: key } });

/** Joins the split part the given key names ('Docker:<project>:<service>') back into its stack. */
export const joinApp = (key: string) =>
  http.post<void>('/apps/join', null, { params: { app: key } });
