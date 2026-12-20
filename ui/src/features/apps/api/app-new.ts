import { http } from '@/lib/api-client';

/**
 * The user's first interaction with a 'new' card: the server clears the tag
 * and pushes the fresh app list to every client.
 */
export const markAppSeen = (key: string) =>
  http.post<void>('/apps/seen', null, { params: { app: key } });
