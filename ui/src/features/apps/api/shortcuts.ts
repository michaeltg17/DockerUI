import { http } from '@/lib/api-client';

import type { Shortcut } from '../types';

export const getIcons = () => http.get<string[]>('/icons');

// The two inputs of a suggestion are named for what the caller holds: the title a card would carry, and the
// container image references a runtime publishes. On an icons endpoint a bare `image` reads as the icon's own
// picture, which is the one thing this call is not sending.
export const suggestIcon = (cardName: string, containerImages: string[]) =>
  http.get<{ icon: string | null }>('/icons/suggest', {
    params: { cardName, containerImage: containerImages },
    // The api reads repeated 'containerImage' params, not bracket-indexed ones.
    paramsSerializer: { indexes: null },
    silentError: true,
  });

// The color travels beside the link rather than inside it: it is a setting of the card this link
// becomes ('DockerUI:Apps[Shortcut:<name>].Color'), and this is the one moment it cannot be written
// there directly — the card-settings verb addresses a card by its key, and a shortcut that has not been
// created has no card to address yet.
export const addShortcut = (shortcut: Shortcut, color: number | null) =>
  http.post<Shortcut[]>('/shortcuts', { ...shortcut, color });

// A shortcut is identified inside 'DockerUI:Shortcuts' by its name, which may contain
// anything, so it travels as a query value rather than a path segment.
export const updateShortcut = (name: string, shortcut: Shortcut) =>
  http.put<Shortcut[]>('/shortcuts', shortcut, { params: { name } });

export const deleteShortcut = (name: string) =>
  http.delete<void>('/shortcuts', { params: { name } });
