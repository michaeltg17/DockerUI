import { http } from '@/lib/api-client';

import type { Shortcut } from '../types';

export const getIcons = () => http.get<string[]>('/icons');

export const suggestIcon = (name: string, images: string[]) =>
  http.get<{ icon: string | null }>('/icons/suggest', {
    params: { name, image: images },
    // The api reads repeated 'image' params, not bracket-indexed ones.
    paramsSerializer: { indexes: null },
    silentError: true,
  });

export const addShortcut = (shortcut: Shortcut) =>
  http.post<Shortcut[]>('/shortcuts', shortcut);

// A shortcut is identified inside 'DockerUI:Shortcuts' by its name, which may contain
// anything, so it travels as a query value rather than a path segment.
export const updateShortcut = (name: string, shortcut: Shortcut) =>
  http.put<Shortcut[]>('/shortcuts', shortcut, { params: { name } });

export const deleteShortcut = (name: string) =>
  http.delete<void>('/shortcuts', { params: { name } });
