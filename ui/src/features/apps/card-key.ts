import type { App } from './types';

/**
 * A card key in the form a person can read: its segments, separated as the server
 * separated them, with the source spelled the way the card's own source tag spells it
 * ('Docker:web-stack:nginx' → 'docker · web-stack · nginx').
 *
 * This is only ever shown when a card's title is not unique in the grid — two stacks,
 * namespaces or sources that share a name — so it is a disambiguator, not a label.
 */
export function describeCardKey(key: string): string {
  return key
    .split(':')
    .map((segment, index) => (index === 0 ? segment.toLowerCase() : segment))
    .join(' · ');
}

/**
 * The cards whose title is not unique in the grid, as a set of card keys: the title
 * ('displayName') is what a person recognises, and two cards may share one — a shortcut
 * named after a stack, the same workload name in two namespaces, two services with the
 * same name in two projects. Those cards show their key as a subtitle; the rest show
 * nothing extra.
 */
export function duplicateTitleKeys(apps: App[]): Set<string> {
  const titles = new Map<string, string[]>();

  for (const app of apps) {
    const key = app.displayName.toLocaleLowerCase();
    titles.set(key, [...(titles.get(key) ?? []), app.key]);
  }

  const duplicates = new Set<string>();

  for (const keys of titles.values())
    if (keys.length > 1) keys.forEach((key) => duplicates.add(key));

  return duplicates;
}
