import type { App } from './types';

export const filterApps = (apps: App[], query: string): App[] => {
  const q = query.trim().toLowerCase();

  if (!q) {
    return apps;
  }

  // Match what a person sees (the title), what the runtime calls it, and the key
  // — searching a k8s namespace or a service name finds the card.
  return apps.filter(
    (app) =>
      app.name.toLowerCase().includes(q) ||
      app.displayName.toLowerCase().includes(q) ||
      app.key.toLowerCase().includes(q),
  );
};
