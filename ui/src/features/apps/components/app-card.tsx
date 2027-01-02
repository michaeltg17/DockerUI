import {
  Combine,
  EyeOff,
  Pencil,
  Play,
  RefreshCw,
  ScrollText,
  Split,
  Square,
  Trash2,
} from 'lucide-react';
import { useState, type DragEvent, type MouseEvent } from 'react';

import { AppMenu, type AppMenuItem } from '@/components/ui/app-menu';
import { ConfirmDialog } from '@/components/ui/confirm-dialog';
import { cn } from '@/utils/cn';

import { getAppLogs } from '../api/get-logs';
import { describeCardKey } from '../card-key';
import {
  useJoinApp,
  useRestartApp,
  useSetAppVisibility,
  useSplitApp,
  useStartApp,
  useStopApp,
} from '../hooks/use-apps';
import { useRescanLan } from '../hooks/use-lan';
import { useDeleteShortcut } from '../hooks/use-shortcuts';
import type { App } from '../types';

import { AppIcon } from './app-icon';
import { EditAppDialog } from './edit-app-dialog';
import { LogsDialog } from './logs-dialog';
import { ShortcutDialog } from './shortcut-dialog';

type AppCardProps = {
  app: App;
  /** True while the docker app is still 'new' (detected, not yet interacted with). */
  isNew: boolean;
  /**
   * True when another card shows this card's title too: the card then spells out
   * its key under the title, which is the only way to tell the two apart.
   */
  showKeyHint: boolean;
  /** Reports the first UI interaction with the card, clearing its 'new' tag. */
  onInteract: () => void;
  draggable: boolean;
  isDragging: boolean;
  /** True while any card is being dragged; suppresses the hover highlight. */
  dragActive: boolean;
  onDragStart: (event: DragEvent<HTMLButtonElement>) => void;
  onDragEnter: (event: DragEvent<HTMLButtonElement>) => void;
  onDragEnd: (event: DragEvent<HTMLButtonElement>) => void;
};

export const AppCard = ({
  app,
  isNew,
  showKeyHint,
  onInteract,
  draggable,
  isDragging,
  dragActive,
  onDragStart,
  onDragEnter,
  onDragEnd,
}: AppCardProps) => {
  const cardClasses = cn(
    'group flex size-full flex-col items-center gap-3 rounded-2xl p-4 transition-colors focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-hidden',
    // While dragging, the cursor hovers other cards and would light them up;
    // drop the hover highlight so only the dragged card looks active.
    !dragActive && 'hover:bg-accent hover:shadow-xs',
  );

  const cardDragProps = {
    draggable,
    onDragStart,
    onDragEnter,
    onDragEnd,
  };
  const startApp = useStartApp();
  const stopApp = useStopApp();
  const restartApp = useRestartApp();
  const splitApp = useSplitApp();
  const joinApp = useJoinApp();
  const setVisibility = useSetAppVisibility();
  const deleteShortcut = useDeleteShortcut();
  const rescanLan = useRescanLan();
  const [logsOpen, setLogsOpen] = useState(false);
  const [editing, setEditing] = useState(false);
  const [deleteOpen, setDeleteOpen] = useState(false);

  // A card is 'not stopped' while the runtime reports it running *or* in the middle of being brought
  // up or taken down, and that is the difference its verbs care about: nothing needs a Start on a card
  // that is already up, and a card the runtime is warming up still needs its Stop.
  const isStopped = app.state === 'stopped';
  // The runtime, not this client, says this card is in between. Nothing here was asked for, so it is
  // not the progress bar below (which belongs to a verb in flight): the card states the runtime's own
  // in-between state on a page that asked for nothing.
  const isTransitioning = app.state === 'transitioning';
  // A runtime app (a docker stack or container, or a kubernetes workload or pod) has
  // live state and actions; shortcuts and lan findings do not.
  const isRuntimeApp = app.source === 'docker' || app.source === 'kubernetes';
  const isStarting = startApp.isPending;
  const isStopping = stopApp.isPending;
  const isRestarting = restartApp.isPending;
  const isBusy = isStarting || isStopping || isRestarting;
  const problem = app.problem;

  // The first interaction clears the 'new' tag server-side; report it only while
  // the flag is set, so the card stops posting once the fresh list has landed.
  const reportInteraction = () => {
    if (isNew) onInteract();
  };

  // As soon as a stop (or restart) is initiated the app is already treated
  // as not running, so the icon darkens immediately — before the daemon
  // reports the new state. A running app with a problem (crash-looping,
  // unhealthy) gets the same stopped look. A card the runtime is still bringing
  // up is not dimmed: a darkened icon would say 'nothing here is up' about a card
  // that is moving, and its progress bar is the answer, not a darker one.
  const isDimmed =
    app.state === 'stopped' || isStopping || isRestarting || problem !== null;

  // Starting and restarting both move toward "running" (green); stopping moves
  // away (red). A restart shows the same green as a start. Both of those are
  // directions this client knows because it asked for them. A transition the
  // runtime reports on its own has no direction to claim - the dashboard cannot
  // tell a card being brought up from one being taken down - so it gets the
  // dashboard's own accent, the colour the 'New' tag and the drop marker already
  // use for "something is happening with this card".
  const progressColor = isStopping
    ? 'bg-red-500'
    : !isBusy && isTransitioning
      ? 'bg-primary'
      : 'bg-green-500';

  // A left click fires 'click'; a middle (wheel) click fires 'auxclick' instead, so the
  // card listens to both and opens the app in a new tab either way.
  const openUrl = (event: MouseEvent) => {
    if (event.button !== 0 && event.button !== 1) return;
    if (isRuntimeApp) reportInteraction();
    if (app.url) {
      window.open(app.url, '_blank', 'noopener,noreferrer');
    }
  };

  // On a scrollable page a middle-button press starts the browser's autoscroll,
  // which swallows the click; suppressing the mousedown default keeps the
  // wheel click on the card (the auxclick above still opens the app).
  const preventWheelScroll = (event: MouseEvent) => {
    if (event.button === 1) event.preventDefault();
  };

  // Selecting any action is the first interaction with the card, which clears its 'new' tag; the
  // submenu entries (Split services) count the same. Every card kind wraps its menu this way, because
  // every card kind can carry the tag.
  const withInteraction = (item: AppMenuItem): AppMenuItem => {
    const onSelect = item.onSelect;
    return {
      ...item,
      onSelect: onSelect
        ? () => {
            reportInteraction();
            onSelect();
          }
        : undefined,
      children: item.children?.map(withInteraction),
    };
  };

  if (!isRuntimeApp) {
    // A discovered service is not a record anyone can edit away: it is a card because something
    // answers on that port. What can be done to it is re-check what its page shows, give it a name
    // and an icon of its own (a card setting - the same dialog a runtime card's Edit opens), and
    // hide it. A shortcut the operator typed in is edited and deleted as a record instead.
    const isLan = app.source === 'lan';

    const shortcutActions: AppMenuItem[] = [
      ...(isLan
        ? [
            {
              id: 'rescan',
              label: 'Rescan',
              icon: <RefreshCw className="size-4" aria-hidden="true" />,
              isLoading: rescanLan.isPending,
              onSelect: () => void rescanLan.mutate(app.key),
            },
          ]
        : []),
      {
        id: 'edit',
        label: 'Edit',
        icon: <Pencil className="size-4" aria-hidden="true" />,
        onSelect: () => setEditing(true),
      },
      {
        id: 'hide',
        label: 'Hide',
        icon: <EyeOff className="size-4" aria-hidden="true" />,
        isLoading: setVisibility.isPending,
        onSelect: () =>
          void setVisibility.mutate({ key: app.key, hidden: true }),
      },
      ...(isLan
        ? []
        : [
            {
              id: 'delete',
              label: 'Delete',
              icon: <Trash2 className="size-4" aria-hidden="true" />,
              onSelect: () => setDeleteOpen(true),
            },
          ]),
    ].map(withInteraction);

    return (
      <>
        <div className="relative size-full">
          <AppMenu
            label={`Actions for ${app.displayName}`}
            items={shortcutActions}
          >
            <button
              type="button"
              onClick={openUrl}
              onAuxClick={openUrl}
              onMouseDown={preventWheelScroll}
              data-state={app.state}
              {...cardDragProps}
              className={cn(cardClasses, isDragging && 'opacity-50')}
            >
              <div className="relative">
                <AppIcon
                  icon={app.icon}
                  name={app.displayName}
                  hue={app.color}
                  className="size-24 text-3xl"
                />
                {isNew && <NewTag />}
              </div>
              <h3 className="max-w-full truncate text-sm font-medium">
                {app.displayName}
              </h3>
              {showKeyHint && (
                // Two shortcuts (or a shortcut and a runtime app) with the same title:
                // say which is which. Only shown then.
                <span
                  className="block max-w-full truncate text-[10px] leading-tight text-muted-foreground"
                  data-card-key={app.key}
                >
                  {describeCardKey(app.key)}
                </span>
              )}
            </button>
          </AppMenu>
          {isDragging && <DropIndicator />}
        </div>
        {isLan ? (
          // A discovered card has no record to edit: its name and icon are card settings, the same
          // 'DockerUI:Apps' entry a runtime card's Edit writes.
          <EditAppDialog
            open={editing}
            app={app}
            onClose={() => setEditing(false)}
          />
        ) : (
          // A shortcut is the card's own record, so its dialog edits the card: the link comes from the
          // record, the color is the card's setting, and a rename moves those settings with it.
          <ShortcutDialog
            open={editing}
            app={app}
            onClose={() => setEditing(false)}
          />
        )}
        {deleteOpen && (
          <ConfirmDialog
            title="Delete shortcut"
            message={`Delete the shortcut "${app.displayName}"? This cannot be undone.`}
            confirmLabel="Delete"
            isPending={deleteShortcut.isPending}
            onConfirm={() => {
              setDeleteOpen(false);
              void deleteShortcut.mutate(app.name);
            }}
            onClose={() => setDeleteOpen(false)}
          />
        )}
      </>
    );
  }

  // A split part (key 'Docker:<project>:<service>') can be joined back into its stack. A
  // docker stack offers Split when at least two services remain, or when one remains next
  // to services already split out (splitting it moves the stack card to parts too).
  // Split/join are docker concepts (compose projects); kubernetes apps never offer them.
  const isPart = app.splitFrom !== null;
  const canSplit =
    app.source === 'docker' &&
    !isPart &&
    (app.services.length >= 2 || app.splitServices.length > 0);

  const joinItem: AppMenuItem = {
    id: 'join',
    label: 'Join',
    icon: <Combine className="size-4" aria-hidden="true" />,
    disabled: joinApp.isPending,
    onSelect: () => void joinApp.mutate(app.key),
  };

  const splitItem: AppMenuItem = {
    id: 'split',
    label: 'Split',
    icon: <Split className="size-4" aria-hidden="true" />,
    children: [
      ...app.services.map((service) => ({
        id: `split-${service.name}`,
        label: service.name,
        disabled: splitApp.isPending,
        onSelect: () =>
          void splitApp.mutate({ key: app.key, services: [service.name] }),
      })),
      // Services already split out: shown checked, not actionable again.
      ...app.splitServices.map((service) => ({
        id: `split-${service}`,
        label: service,
        selected: true,
      })),
    ],
  };

  const actions: AppMenuItem[] = [
    {
      id: 'edit',
      label: 'Edit',
      icon: <Pencil className="size-4" aria-hidden="true" />,
      onSelect: () => setEditing(true),
    },
    {
      id: 'start',
      label: 'Start',
      icon: <Play className="size-4" aria-hidden="true" />,
      disabled: isBusy || !isStopped,
      isLoading: startApp.isPending,
      onSelect: () => void startApp.mutate(app.key),
    },
    {
      id: 'stop',
      label: 'Stop',
      icon: <Square className="size-4" aria-hidden="true" />,
      disabled: isBusy || isStopped,
      isLoading: stopApp.isPending,
      onSelect: () => void stopApp.mutate(app.key),
    },
    {
      id: 'restart',
      label: 'Restart',
      icon: (
        <RefreshCw
          className={cn('size-4', isBusy && 'animate-spin')}
          aria-hidden="true"
        />
      ),
      disabled: isBusy || isStopped,
      isLoading: restartApp.isPending,
      onSelect: () => void restartApp.mutate(app.key),
    },
    ...(isPart ? [joinItem] : canSplit ? [splitItem] : []),
    {
      id: 'logs',
      label: 'View logs',
      icon: <ScrollText className="size-4" aria-hidden="true" />,
      onSelect: () => setLogsOpen(true),
    },
    {
      id: 'hide',
      label: 'Hide',
      icon: <EyeOff className="size-4" aria-hidden="true" />,
      isLoading: setVisibility.isPending,
      onSelect: () => void setVisibility.mutate({ key: app.key, hidden: true }),
    },
  ].map(withInteraction);

  return (
    <>
      <div className="relative size-full">
        <AppMenu label={`Actions for ${app.displayName}`} items={actions}>
          <button
            type="button"
            onClick={openUrl}
            onAuxClick={openUrl}
            onMouseDown={preventWheelScroll}
            data-state={app.state}
            {...cardDragProps}
            className={cn(cardClasses, isDragging && 'opacity-50')}
          >
            <div className="relative">
              <AppIcon
                icon={app.icon}
                name={app.displayName}
                hue={app.color}
                className={cn(
                  'size-24 text-3xl transition-[filter] duration-200',
                  isDimmed && 'brightness-50',
                )}
              />
              {isNew && <NewTag />}
              {(app.state === 'stopped' || problem !== null) && (
                <span
                  role="button"
                  tabIndex={0}
                  aria-label={`Start ${app.displayName}`}
                  onClick={(event) => {
                    event.stopPropagation();
                    reportInteraction();
                    void startApp.mutate(app.key);
                  }}
                  onKeyDown={(event) => {
                    if (event.key !== 'Enter' && event.key !== ' ') return;
                    event.preventDefault();
                    event.stopPropagation();
                    reportInteraction();
                    void startApp.mutate(app.key);
                  }}
                  className="absolute inset-0 flex cursor-pointer items-center justify-center"
                >
                  <span className="flex size-10 items-center justify-center rounded-full bg-slate-900/40 transition-opacity duration-150 group-hover:opacity-0">
                    <Square
                      className="size-4 fill-white text-white"
                      aria-hidden="true"
                    />
                  </span>
                  <span className="absolute top-1/2 left-1/2 flex size-10 -translate-1/2 items-center justify-center rounded-full bg-slate-900/40 opacity-0 transition-opacity duration-150 group-hover:opacity-100">
                    <Play
                      className="size-4 fill-white text-white"
                      aria-hidden="true"
                    />
                  </span>
                </span>
              )}
              {problem !== null && (
                <span
                  role="img"
                  aria-label={problem}
                  title={problem}
                  className="absolute -top-1 -right-1 flex size-6 items-center justify-center rounded-full bg-red-500 text-sm font-bold text-white"
                >
                  !
                </span>
              )}
              {(isBusy || isTransitioning) && (
                <span
                  role="progressbar"
                  aria-label={`Updating ${app.displayName}`}
                  className="absolute inset-x-3 bottom-2 h-1 overflow-hidden rounded-full bg-slate-900/30"
                >
                  <span
                    className={cn(
                      'block h-full w-1/3 animate-progress-slide rounded-full',
                      progressColor,
                    )}
                  />
                </span>
              )}
            </div>

            <h3 className="max-w-full min-w-0 truncate text-sm font-medium">
              {app.displayName}
            </h3>
            {showKeyHint && (
              // Another card carries this same title, so the card says what makes it
              // itself: its key, spelled out. Only shown in that case.
              <span
                className="block max-w-full truncate text-[10px] leading-tight text-muted-foreground"
                data-card-key={app.key}
              >
                {describeCardKey(app.key)}
              </span>
            )}
          </button>
        </AppMenu>
        {isDragging && <DropIndicator />}
      </div>
      <EditAppDialog
        open={editing}
        app={app}
        onClose={() => setEditing(false)}
      />
      <LogsDialog
        open={logsOpen}
        title={`${app.displayName} logs`}
        scope={app.key}
        fetchLogs={() => getAppLogs(app.key)}
        onClose={() => setLogsOpen(false)}
      />
    </>
  );
};

/**
 * The 'new' tag: this card appeared after the dashboard's first observation and nobody has used it
 * yet. Every card kind renders it the same way, so a new shortcut or a newly discovered service is as
 * findable as a stack that was just deployed.
 */
const NewTag = () => (
  // Centered on the icon's top edge: half the tag inside, half outside.
  <span className="absolute top-0 left-1/2 -translate-1/2 rounded-full bg-primary px-1.5 py-0.5 text-[10px] leading-none font-semibold tracking-wide text-primary-foreground uppercase">
    New
  </span>
);

/** The vertical bar marking where the dragged card will be placed. */
const DropIndicator = () => (
  <span
    data-drop-indicator
    aria-hidden="true"
    className="pointer-events-none absolute inset-y-3 -left-1.5 w-1 rounded-full bg-primary"
  />
);
