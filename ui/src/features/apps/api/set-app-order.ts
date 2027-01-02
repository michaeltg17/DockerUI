import { http } from '@/lib/api-client';

/** Persist the custom order of the cards: their card keys, in display order. */
export const setAppOrder = async (keys: string[]): Promise<void> => {
  await http.put('/apps/order', { order: keys });
};
