export type AppState = 'running' | 'stopped';

export type AppSource = 'docker' | 'kubernetes' | 'shortcut' | 'lan';

export interface AppService {
  name: string;
  containerId: string;
  image: string | null;
  isRunning: boolean;
}

export interface App {
  /**
   * The card's qualified identity ('Docker:web-stack', 'Docker:web-stack:nginx',
   * 'Kubernetes:<namespace>:<kind>:<name>', 'Shortcut:<name>', 'Lan:<host>:<port>') —
   * the first segment is the source, spelled as the server spells it (unlike the `source`
   * field below, which is camelCase). Every API call and every per-card setting addresses
   * a card by this; it is the only member that is unique across the grid. Never shown as a
   * title — see `describeCardKey` for the human-readable form used as a disambiguating
   * subtitle.
   */
  key: string;
  /**
   * The name the runtime knows the app by (the compose project, the split-out service, the
   * container, the workload, the shortcut). Shown and searched, never used to look anything
   * up: two cards can share one name.
   */
  name: string;
  /**
   * The name shown on the card: for docker apps the per-app override, for
   * shortcuts the enriched page title (LAN) or the shortcut name, else `name`.
   */
  displayName: string;
  icon: string | null;
  /**
   * What the operator set for this card's icon, spelled exactly as the settings file holds it:
   * null is no override (the runtime's own icon decides), `''` is an explicit 'no icon', a path is
   * that icon. `icon` above is the resolved result — a form prefilled from it turns every save into
   * an override nobody chose, which is why the edit dialog reads this one instead.
   */
  iconOverride: string | null;
  state: AppState;
  url: string | null;
  /**
   * The url the operator set, or null when the url above is what the runtime resolves (a published
   * port, a shortcut's own link, a discovered endpoint). Same reason as `iconOverride`.
   */
  urlOverride: string | null;
  services: AppService[];
  source: AppSource;
  /**
   * The hue of the initials icon: a random hue decided once (when the app was
   * first seen, or the shortcut was created), persisted server-side and never
   * changed by the app. The API resolves a hue for every app before it reaches
   * the wire, so this is never null.
   */
  color: number;
  /**
   * Whether the docker app is still tagged 'new': detected after the dashboard's
   * first observation and not yet interacted with. Persisted server-side and
   * cleared by the first interaction with the card; always false for shortcuts
   * and lan apps.
   */
  isNew: boolean;
  /**
   * The human-readable problem the app is in (crashed, crash-looping, unhealthy,
   * ...), shown as a badge on the card. Null when healthy; always null for
   * shortcuts and lan apps.
   */
  problem: string | null;
  /**
   * The card key of the stack a split part was split out of (its key is
   * 'docker:<project>:<service>'). Null for whole stacks, standalone containers, and
   * shortcuts.
   */
  splitFrom: string | null;
  /**
   * The services split out of this stack, shown checked in its Split submenu;
   * empty when none are split.
   */
  splitServices: string[];
}

export interface Shortcut {
  name: string;
  icon: string | null;
  url: string;
}
