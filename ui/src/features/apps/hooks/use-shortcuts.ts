import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import {
  addShortcut,
  deleteShortcut,
  getIcons,
  suggestIcon,
  updateShortcut,
} from '../api/shortcuts';
import type { Shortcut } from '../types';

import { APPS_QUERY_KEY } from './use-apps';

const ICONS_QUERY_KEY = ['icons'] as const;

/** Icon paths rarely change, so cache them for the whole session. */
export const useIcons = () =>
  useQuery({
    queryKey: ICONS_QUERY_KEY,
    queryFn: getIcons,
    staleTime: Infinity,
  });

/**
 * The icon the api would auto-resolve for a card name (and its container images), using
 * the same catalogs as the app cards. Cached like the icon list: it only
 * changes when the name or the catalogs do.
 */
export const useIconSuggestion = (
  cardName: string,
  containerImages: string[] = [],
) =>
  useQuery({
    queryKey: [...ICONS_QUERY_KEY, 'suggest', cardName.trim(), containerImages],
    queryFn: () => suggestIcon(cardName.trim(), containerImages),
    enabled: cardName.trim().length > 0,
    staleTime: Infinity,
  });

const useShortcutMutation = <TVariables>(
  mutationFn: (variables: TVariables) => Promise<unknown>,
) => {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn,
    onSuccess: () => {
      // Shortcuts are merged into the apps feed, so refresh it. The SignalR
      // broadcast also pushes the change; refetching makes it immediate.
      void queryClient.invalidateQueries({ queryKey: APPS_QUERY_KEY });
    },
  });
};

/**
 * Creates a shortcut. The color of the card it becomes is a separate variable, not a field of the
 * shortcut record: the record is the link, the color is a setting of the card.
 */
export const useAddShortcut = () =>
  useShortcutMutation(
    ({ shortcut, color }: { shortcut: Shortcut; color: number | null }) =>
      addShortcut(shortcut, color),
  );

export const useUpdateShortcut = () =>
  useShortcutMutation(
    ({ name, shortcut }: { name: string; shortcut: Shortcut }) =>
      updateShortcut(name, shortcut),
  );

export const useDeleteShortcut = () => useShortcutMutation(deleteShortcut);
