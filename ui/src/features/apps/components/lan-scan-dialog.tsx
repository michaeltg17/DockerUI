import { ChevronDown, ChevronRight } from 'lucide-react';
import { useMemo, useState, type FormEvent, type MouseEvent } from 'react';

import { Button } from '@/components/ui/button';
import { Dialog } from '@/components/ui/dialog';
import { FieldError } from '@/components/ui/field-error';
import { Input } from '@/components/ui/input';
import { getErrorMessage } from '@/lib/api-client';

import { describeCardKey } from '../card-key';
import { useApps } from '../hooks/use-apps';
import {
  useCancelLanScan,
  useLanScan,
  useStartLanScan,
  useWriteLanCards,
} from '../hooks/use-lan';
import { useSettings } from '../hooks/use-settings';
import type { LanCoverageReason, LanScanRow, LanScanSnapshot } from '../types';

import { AppIcon } from './app-icon';

/**
 * The subnet an empty field means, shown while the field is empty. The api's
 * LanScanOptions.DefaultSubnet is the same value: one default, stated in both places it is read.
 */
const DEFAULT_SUBNET = '192.168.1.0/24'; // NOSONAR - an intentional example default, not a connection target

const MIN_PORT = 1;
const MAX_PORT = 65_535;

/**
 * What a port answers, for the endpoints that speak no HTTP. A machine's plumbing is easier recognised
 * by the protocol that usually lives on the port than by the address, and the list of services is the
 * one a person reads, so the wording lives here rather than in the scanner: the api sends codes and
 * numbers, this says what they are.
 */
const SERVICE_BY_PORT: Readonly<Record<number, string>> = {
  21: 'FTP',
  22: 'SSH',
  23: 'Telnet',
  25: 'SMTP',
  53: 'DNS',
  67: 'DHCP',
  110: 'POP3',
  135: 'RPC',
  139: 'NetBIOS',
  143: 'IMAP',
  161: 'SNMP',
  389: 'LDAP',
  445: 'SMB',
  548: 'AFP',
  631: 'CUPS',
  993: 'IMAPS',
  1080: 'Proxy',
  1433: 'MSSQL',
  1883: 'MQTT',
  2049: 'NFS',
  3306: 'MySQL',
  3389: 'RDP',
  5353: 'mDNS',
  5432: 'PostgreSQL',
  5900: 'VNC',
  6379: 'Redis',
  8091: 'Jellyfin',
  11211: 'Memcached',
  27017: 'MongoDB',
};

/** Why an address is already on the dashboard, in the words the dialog owns. */
const COVERAGE_LABEL: Record<LanCoverageReason, string> = {
  coveredByRuntime: 'a deployed app publishes this port',
  existingShortcut: 'a shortcut opens this address',
  existingCard: 'already on the dashboard as a card',
};

type LanScanDialogProps = {
  open: boolean;
  onClose: () => void;
};

export const LanScanDialog = ({ open, onClose }: LanScanDialogProps) => {
  if (!open) return null;
  return <LanScanDialogContent onClose={onClose} />;
};

/**
 * Mounted fresh every time the dialog opens, so the fields always start from what the settings hold
 * rather than from the last time the dialog was open. What a scan found is not this dialog's state: it
 * lives server-side, and reopening reads the scan that was started, including one still running.
 */
const LanScanDialogContent = ({ onClose }: { onClose: () => void }) => {
  const { data: settings } = useSettings();
  const { data: apps } = useApps();
  const { data: scan, isPending } = useLanScan();

  const startScan = useStartLanScan();
  const cancelScan = useCancelLanScan();
  const writeCards = useWriteLanCards();

  const savedSubnet = settings?.lan?.subnet ?? '';
  const [subnet, setSubnet] = useState(savedSubnet);
  const [portFrom, setPortFrom] = useState('');
  const [portTo, setPortTo] = useState('');
  const [selected, setSelected] = useState<ReadonlySet<string>>(new Set());
  const [anchor, setAnchor] = useState<string | null>(null);
  // The two sections that are not what a person came here for start closed: machine plumbing they did not
  // ask about, and addresses that already have a card.
  const [collapsed, setCollapsed] = useState<ReadonlySet<string>>(
    () => new Set(['other', 'covered']),
  );

  const trimmedSubnet = subnet.trim();
  const subnetError = validateSubnet(trimmedSubnet);
  const portsError = validatePorts(portFrom, portTo);

  const sections = useMemo(() => splitRows(scan), [scan]);
  const selectableKeys = useMemo(
    () => [...sections.services, ...sections.other].map((row) => row.key),
    [sections],
  );

  const running = scan?.stage === 'running';
  const foundRows = scan?.rows ?? [];

  const start = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (subnetError !== null || portsError !== null) return;

    startScan.mutate({
      subnet: trimmedSubnet,
      ports: portsOf(portFrom, portTo),
    });

    // A new scan starts from an empty list, so a selection made from the old one is not a selection:
    // the rows it named are not on screen any more.
    setSelected(new Set());
    setAnchor(null);
  };

  const pickRow = (row: LanScanRow, event: MouseEvent<HTMLButtonElement>) => {
    if (event.shiftKey && anchor !== null) {
      // Shift extends over the order the rows are shown in, not over what was clicked before: the
      // range a person means is the range they can see.
      const from = selectableKeys.indexOf(anchor);
      const to = selectableKeys.indexOf(row.key);

      if (from !== -1 && to !== -1) {
        const [first, last] = from <= to ? [from, to] : [to, from];
        setSelected(new Set(selectableKeys.slice(first, last + 1)));
      }
    } else if (event.ctrlKey || event.metaKey) {
      setSelected((current) => {
        const next = new Set(current);
        if (next.has(row.key)) next.delete(row.key);
        else next.add(row.key);
        return next;
      });
    } else {
      setSelected(new Set([row.key]));
    }

    setAnchor(row.key);
  };

  const toggleSection = (rows: LanScanRow[]) => {
    setSelected((current) => {
      const next = new Set(current);
      const everyOne = rows.every((row) => current.has(row.key));

      for (const row of rows) {
        if (everyOne) next.delete(row.key);
        else next.add(row.key);
      }

      return next;
    });
  };

  const toggleSectionOpen = (id: string) => {
    setCollapsed((current) => {
      const next = new Set(current);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
  };

  const writeSelected = (hidden: boolean) => {
    if (selected.size === 0) return;

    writeCards.mutate(
      { keys: [...selected], hidden },
      { onSuccess: () => setSelected(new Set()) },
    );
  };

  const startError = startScan.isError
    ? getErrorMessage(startScan.error, 'The scan could not start.')
    : null;

  return (
    <Dialog
      title="LAN Scanner"
      layered
      onClose={onClose}
      className="flex max-w-2xl flex-col"
    >
      <form
        onSubmit={start}
        className="flex flex-col gap-3 border-b border-border p-3"
      >
        <div className="flex flex-wrap items-end gap-2">
          <label className="flex min-w-44 flex-1 flex-col gap-1 text-sm">
            <span className="font-medium">Subnet</span>
            <Input
              type="text"
              autoComplete="off"
              spellCheck={false}
              placeholder={DEFAULT_SUBNET}
              aria-invalid={subnetError !== null}
              value={subnet}
              onChange={(event) => setSubnet(event.target.value)}
            />
          </label>

          <label className="flex w-24 flex-col gap-1 text-sm">
            <span className="font-medium">Ports from</span>
            <Input
              type="number"
              inputMode="numeric"
              min={MIN_PORT}
              max={MAX_PORT}
              placeholder={String(MIN_PORT)}
              aria-invalid={portsError !== null}
              value={portFrom}
              onChange={(event) => setPortFrom(event.target.value)}
            />
          </label>

          <label className="flex w-24 flex-col gap-1 text-sm">
            <span className="font-medium">Ports to</span>
            <Input
              type="number"
              inputMode="numeric"
              min={MIN_PORT}
              max={MAX_PORT}
              placeholder={String(MAX_PORT)}
              aria-invalid={portsError !== null}
              value={portTo}
              onChange={(event) => setPortTo(event.target.value)}
            />
          </label>

          <div className="flex items-center gap-2">
            <Button
              type="submit"
              isLoading={running === true}
              disabled={
                subnetError !== null || portsError !== null || running === true
              }
            >
              Start scan
            </Button>
            <Button
              type="button"
              variant="outline"
              onClick={() => cancelScan.mutate()}
              disabled={running !== true}
            >
              Cancel
            </Button>
          </div>
        </div>

        <FieldError
          error={subnetError ?? portsError ?? startError}
          hint="Leave the subnet empty to scan 192.168.1.0/24, and both port fields to sweep every port."
        />
      </form>

      <div className="border-b border-border px-4 py-2 text-xs text-muted-foreground">
        <p role="status">{describeScan(scan, isPending)}</p>
      </div>

      <div className="flex flex-col gap-2 p-3">
        {foundRows.length === 0 ? (
          <p className="py-6 text-center text-sm text-muted-foreground">
            Nothing to choose yet. A scan over a whole subnet takes minutes, and
            its list fills as it goes.
          </p>
        ) : (
          <>
            <RowSection
              id="services"
              title="Web services"
              rows={sections.services}
              collapsed={collapsed.has('services')}
              selected={selected}
              onToggleOpen={toggleSectionOpen}
              onToggleAll={toggleSection}
              onPickRow={pickRow}
            />
            <RowSection
              id="other"
              title="Non-web endpoints"
              rows={sections.other}
              collapsed={collapsed.has('other')}
              selected={selected}
              onToggleOpen={toggleSectionOpen}
              onToggleAll={toggleSection}
              onPickRow={pickRow}
            />
            <RowSection
              id="covered"
              title="Already on the dashboard"
              rows={sections.covered}
              collapsed={collapsed.has('covered')}
              selected={selected}
              onToggleOpen={toggleSectionOpen}
              onPickRow={pickRow}
              coveredNote={(row) => coverageNote(row, apps)}
              onAddAnyway={(row) =>
                writeCards.mutate({ keys: [row.key], hidden: false })
              }
            />
          </>
        )}
      </div>

      <div className="flex items-center justify-between gap-2 border-t border-border p-3">
        <p className="text-xs text-muted-foreground">
          {selected.size === 0
            ? 'Select the services to add, and Hide for the ones that are not wanted on the dashboard.'
            : `${selected.size} selected`}
        </p>
        <div className="flex gap-2">
          <Button
            type="button"
            variant="outline"
            onClick={() => writeSelected(true)}
            disabled={selected.size === 0 || writeCards.isPending}
          >
            {`Hide ${selected.size}`}
          </Button>
          <Button
            type="button"
            onClick={() => writeSelected(false)}
            disabled={selected.size === 0 || writeCards.isPending}
          >
            {`Add ${selected.size}`}
          </Button>
        </div>
      </div>
    </Dialog>
  );
};

type RowSectionProps = {
  id: string;
  title: string;
  rows: LanScanRow[];
  collapsed: boolean;
  selected: ReadonlySet<string>;
  onToggleOpen: (id: string) => void;
  onToggleAll?: (rows: LanScanRow[]) => void;
  onPickRow: (row: LanScanRow, event: MouseEvent<HTMLButtonElement>) => void;
  /** Names the card that already shows the endpoint, for a covered section's rows. */
  coveredNote?: (row: LanScanRow) => string;
  onAddAnyway?: (row: LanScanRow) => void;
};

/**
 * A section of the list: a header that opens, closes and selects the whole section, and one row per
 * endpoint. The two collapsed sections are collapsed because they are not what a person came here for:
 * machine plumbing they did not ask about, and addresses that already have a card.
 */
const RowSection = ({
  id,
  title,
  rows,
  collapsed,
  selected,
  onToggleOpen,
  onToggleAll,
  onPickRow,
  coveredNote,
  onAddAnyway,
}: RowSectionProps) => {
  if (rows.length === 0) return null;

  const everyOne = rows.every((row) => selected.has(row.key));

  return (
    <section className="flex flex-col gap-1">
      <div className="flex items-center gap-2">
        <button
          type="button"
          onClick={() => onToggleOpen(id)}
          aria-expanded={!collapsed}
          data-section={id}
          className="flex items-center gap-1 rounded-md p-1 text-sm font-medium transition-colors hover:bg-accent focus-visible:ring-1 focus-visible:ring-ring focus-visible:outline-hidden"
        >
          {collapsed ? (
            <ChevronRight className="size-4" aria-hidden="true" />
          ) : (
            <ChevronDown className="size-4" aria-hidden="true" />
          )}
          {`${title} (${rows.length})`}
        </button>

        {onToggleAll ? (
          <label className="flex items-center gap-1.5 text-xs text-muted-foreground">
            <input
              type="checkbox"
              className="size-4 accent-primary"
              checked={everyOne}
              onChange={() => onToggleAll(rows)}
              aria-label={`Select all ${title.toLowerCase()}`}
            />
            Select all
          </label>
        ) : null}
      </div>

      {collapsed ? null : (
        <div
          role="listbox"
          aria-multiselectable="true"
          className="flex flex-col gap-1"
        >
          {rows.map((row) =>
            coveredNote ? (
              <CoveredRow
                key={row.key}
                row={row}
                note={coveredNote(row)}
                onAddAnyway={() => onAddAnyway?.(row)}
              />
            ) : (
              <SelectableRow
                key={row.key}
                row={row}
                selected={selected.has(row.key)}
                onPick={(event) => onPickRow(row, event)}
              />
            ),
          )}
        </div>
      )}
    </section>
  );
};

const rowIconName = (row: LanScanRow) => row.title ?? row.name;

const SelectableRow = ({
  row,
  selected,
  onPick,
}: {
  row: LanScanRow;
  selected: boolean;
  onPick: (event: MouseEvent<HTMLButtonElement>) => void;
}) => (
  <button
    type="button"
    role="option"
    aria-selected={selected}
    data-card-key={row.key}
    data-endpoint-kind={row.kind}
    onClick={onPick}
    className={`flex w-full items-center gap-3 rounded-lg border p-2 text-left transition-colors focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-hidden ${
      selected
        ? 'border-primary bg-accent'
        : 'border-transparent hover:bg-accent/60'
    }`}
  >
    <AppIcon
      icon={row.icon}
      name={rowIconName(row)}
      className="size-9 shrink-0 text-xs"
    />
    <span className="min-w-0 flex-1">
      <span className="block truncate text-sm font-medium">
        {row.kind === 'other' ? nonWebLabel(row) : rowIconName(row)}
      </span>
      <span className="block truncate text-xs text-muted-foreground">
        {row.url}
      </span>
    </span>
  </button>
);

/**
 * A row for an address that already has a card. It is not selectable - a second card for the same
 * endpoint is what the dedup exists to avoid - but the person reading the list decides: 'add anyway'
 * writes the card whatever the reason was.
 */
const CoveredRow = ({
  row,
  note,
  onAddAnyway,
}: {
  row: LanScanRow;
  note: string;
  onAddAnyway: () => void;
}) => (
  <div
    data-card-key={row.key}
    data-coverage={row.coverage ?? undefined}
    className="flex w-full items-center gap-3 rounded-lg border border-transparent p-2"
  >
    <AppIcon
      icon={row.icon}
      name={rowIconName(row)}
      className="size-9 shrink-0 text-xs opacity-60"
    />
    <span className="min-w-0 flex-1">
      <span className="block truncate text-sm text-muted-foreground">
        {rowIconName(row)}
      </span>
      <span className="block truncate text-xs text-muted-foreground">
        {`${row.url} · ${note}`}
      </span>
    </span>
    <Button type="button" variant="outline" size="sm" onClick={onAddAnyway}>
      Add anyway
    </Button>
  </div>
);

/** The endpoints as the list shows them: services, machine plumbing, and what already has a card. */
const splitRows = (scan: LanScanSnapshot | undefined) => {
  const services: LanScanRow[] = [];
  const other: LanScanRow[] = [];
  const covered: LanScanRow[] = [];

  for (const row of scan?.rows ?? []) {
    if (row.coverage !== null) covered.push(row);
    else if (row.kind === 'other') other.push(row);
    else services.push(row);
  }

  return { services, other, covered };
};

/** What the scan is doing, in one line: a wide subnet is minutes of counting, and the counts say how far it got. */
const describeScan = (
  scan: LanScanSnapshot | undefined,
  isPending: boolean,
) => {
  if (isPending) return 'Reading the scanner…';
  if (!scan || scan.stage === 'idle')
    return 'No scan has run since this dashboard started.';

  const progress = scan.progress;
  const found = scan.rows.length;

  if (scan.stage === 'failed') return scan.error ?? 'The scan stopped.';

  const counts =
    progress === null
      ? ''
      : progress.phase === 'liveness'
        ? `Looking for hosts: ${progress.hostsChecked} of ${progress.hostsTotal} asked${
            progress.hostsSkipped > 0
              ? `, ${progress.hostsSkipped} skipped`
              : ''
          }, ${progress.hostsAlive} answering`
        : `Sweeping ports: ${progress.probesCompleted} of ${progress.probesTotal} endpoints, ${progress.endpointsFound} open`;

  const state =
    scan.stage === 'running'
      ? counts
      : scan.stage === 'cancelled'
        ? `Scan stopped${counts === '' ? '' : ` where it had got to: ${counts}`}`
        : `Scan finished`;

  return [state, `${found} endpoints in the list`]
    .filter((part) => part !== '')
    .join(' · ');
};

/** The note on a covered row: the kind of card that shows it, and which one. */
const coverageNote = (
  row: LanScanRow,
  apps: { key: string; displayName: string }[] | undefined,
) => {
  const reason = row.coverage === null ? '' : COVERAGE_LABEL[row.coverage];

  if (row.coveredBy === null) return reason;

  const card = apps?.find((app) => app.key === row.coveredBy);

  return `${reason}: ${card?.displayName ?? describeCardKey(row.coveredBy)}`;
};

const nonWebLabel = (row: LanScanRow) => {
  const service = SERVICE_BY_PORT[row.port];

  return service === undefined
    ? `Port ${row.port} · ${row.host}`
    : `${service} (${row.port}) · ${row.host}`;
};

/**
 * The dialog's CIDR check: an IPv4 network address (four octets of at most 255) and a prefix length of
 * at most 32. An empty value is valid and scans the default subnet.
 */
const validateSubnet = (value: string): string | null => {
  if (value.length === 0) return null;

  const [address, prefix, ...rest] = value.split('/');

  if (rest.length > 0 || !isIpv4Address(address))
    return `Use an IPv4 CIDR, e.g. '${DEFAULT_SUBNET}'.`;

  return isPrefixLength(prefix)
    ? null
    : 'The prefix length must be between 0 and 32.';
};

/** Both fields empty asks for every port, which is what a discovery scan wants; a half-filled range is a mistake. */
const validatePorts = (from: string, to: string): string | null => {
  if (from.length === 0 && to.length === 0) return null;

  if (from.length === 0 || to.length === 0)
    return 'Enter both ports, or leave both fields empty to sweep every port.';

  const first = parsePort(from);
  const last = parsePort(to);

  if (first === null || last === null)
    return `Ports must be between ${MIN_PORT} and ${MAX_PORT}.`;

  return first > last ? 'The first port cannot be above the last.' : null;
};

const portsOf = (from: string, to: string) => {
  if (from.length === 0 && to.length === 0) return null;

  const first = parsePort(from);
  const last = parsePort(to);

  if (first === null || last === null) return null;

  return { from: first, to: last };
};

const parsePort = (value: string) => {
  if (value.length === 0) return null;

  const parsed = Number(value);

  return Number.isInteger(parsed) && parsed >= MIN_PORT && parsed <= MAX_PORT
    ? parsed
    : null;
};

const isIpv4Address = (value: string | undefined): boolean =>
  value !== undefined &&
  value.split('.').length === 4 &&
  value
    .split('.')
    .every((octet) => /^\d{1,3}$/.test(octet) && Number(octet) <= 255);

const isPrefixLength = (value: string | undefined): boolean =>
  value !== undefined && /^\d{1,2}$/.test(value) && Number(value) <= 32;
