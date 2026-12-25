/**
 * What the runtime reported about this card in the current reading. 'transitioning' is the
 * runtime's own in-between state (a health check that has not accepted a container yet, a pod
 * being scheduled or drained) - never a record of a verb the dashboard was asked to run.
 */
export type AppState = 'running' | 'transitioning' | 'stopped';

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
   * The hue of the initials icon: what the operator chose for this card, or the hue the api derives
   * from the card's identity (`AppCatalog.IconHue`) when nobody chose one. The api resolves a hue for
   * every card before it reaches the wire, so this is never null, and nothing the app derives is ever
   * stored — the same card comes back in the same color in a fresh process.
   */
  color: number;
  /**
   * The hue the operator chose, or null when none is set and the color above is the derived one.
   * Same reason as `iconOverride`: a dialog prefilled from the resolved color would write a color
   * nobody chose on its first ordinary save, and 'Auto' would have nothing to mean.
   */
  colorOverride: number | null;
  /**
   * Whether the card is still tagged 'new': it appeared after the dashboard's first observation and has
   * not been interacted with yet. Persisted server-side and cleared by the first interaction with the
   * card. Every source is observed the same way, so a shortcut that was just added and a service a scan
   * just found are tagged like a stack that was just deployed.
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

/** Where the dashboard's one LAN scan stands. A second scan is refused while one runs. */
export type LanScanStage =
  'idle' | 'running' | 'completed' | 'cancelled' | 'failed';

/** Which pass of a scan is running: who is home, then the ports of the machines that answered. */
export type LanScanPhase = 'liveness' | 'ports';

/** Whether an endpoint answers HTTP. A port that answers nothing speakable HTTP is machine plumbing. */
export type LanEndpointKind = 'web' | 'other';

/**
 * Why a scan does not need to add an address it reached, spelled as the API spells it (an enum member,
 * camelCase). Codes, never sentences: the wording is the dialog's. The last one is the reason a hidden
 * card exists — an endpoint a person hid on purpose is not offered again.
 */
export type LanCoverageReason =
  'coveredByRuntime' | 'existingShortcut' | 'existingCard';

export interface LanScanOptions {
  subnet: string;
  portFrom: number;
  portTo: number;
}

/**
 * How far a running scan has come. The counts are what the scan did, not an estimate, so the last
 * report of a cancelled scan says where the search stopped.
 */
export interface LanScanProgress {
  phase: LanScanPhase;
  hostsTotal: number;
  hostsSkipped: number;
  hostsAlive: number;
  hostsChecked: number;
  probesCompleted: number;
  probesTotal: number;
  endpointsFound: number;
}

/**
 * One endpoint a scan reached: the row of the scanner's list, and the card it becomes when the operator
 * selects it. A row is one endpoint (`host:port`), never one machine.
 */
export interface LanScanRow {
  /** The key of the card this endpoint would become, and of the card it already is. */
  key: string;
  host: string;
  port: number;
  url: string;
  /** What the endpoint's address calls it — the only name an endpoint always has. */
  name: string;
  /** What the endpoint's own page called itself, when it had one. */
  title: string | null;
  icon: string | null;
  kind: LanEndpointKind;
  /** Why this address is already on the dashboard, or null when no card shows it yet. */
  coverage: LanCoverageReason | null;
  /** The card that already opens this address, by its key. */
  coveredBy: string | null;
}

/** Everything the dashboard's one LAN scan knows. A push over the hub and `GET /api/lan/scan` are this. */
export interface LanScanSnapshot {
  stage: LanScanStage;
  /** What the scan was asked for, so the dialog can name the range its numbers describe. */
  options: LanScanOptions | null;
  progress: LanScanProgress | null;
  rows: LanScanRow[];
  /** Why a scan stopped on its own terms; the dialog words it. */
  error: string | null;
}
