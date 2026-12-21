import { useEffect, useMemo, useState } from 'react';

import { Logo } from '@/components/ui/logo';
import { useNotifications } from '@/components/ui/notifications';
import { SearchBar } from '@/components/ui/search-bar';
import { Spinner } from '@/components/ui/spinner';
import { AuthStatusDialog } from '@/features/auth';
import { cn } from '@/utils/cn';

import { getLogs } from './api/get-logs';
import { AppsGrid } from './components/apps-grid';
import { DashboardMenu } from './components/dashboard-menu';
import { HiddenAppsDialog } from './components/hidden-apps-dialog';
import { LanScanDialog } from './components/lan-scan-dialog';
import { LogsDialog } from './components/logs-dialog';
import { RenameDialog } from './components/rename-dialog';
import { ShortcutDialog } from './components/shortcut-dialog';
import { filterApps } from './filter-apps';
import { useApps, useMarkAppSeen, useSetAppOrder } from './hooks/use-apps';
import { useAppsHub } from './hooks/use-apps-hub';
import { useScanLan } from './hooks/use-lan';
import { useSettings } from './hooks/use-settings';

export const AppsPage = () => {
  const { data, isPending, isError, refetch } = useApps();
  const markAppSeen = useMarkAppSeen();
  const setOrder = useSetAppOrder();
  const { data: settings } = useSettings();
  const [query, setQuery] = useState('');
  const [logsOpen, setLogsOpen] = useState(false);
  const [shortcutOpen, setShortcutOpen] = useState(false);
  const [renameOpen, setRenameOpen] = useState(false);
  const [hiddenAppsOpen, setHiddenAppsOpen] = useState(false);
  const [lanScanOpen, setLanScanOpen] = useState(false);
  const [authStatusOpen, setAuthStatusOpen] = useState(false);

  useAppsHub();

  // The document title follows the dashboard name from settings (static meta
  // lives in index.html; react-helmet-async was dropped as React 19 dead code).
  useEffect(() => {
    if (settings?.name) document.title = settings.name;
  }, [settings?.name]);

  const scanLan = useScanLan();

  const runScanLan = (subnet: string) => {
    // A LAN scan can take a while, so show a persistent notification with a
    // spinner while it runs and update it in place once the result arrives.
    const pendingId = useNotifications.getState().addNotification({
      type: 'info',
      title: 'Scanning LAN…',
      message: 'Looking for services on your network.',
      pending: true,
    });

    void scanLan
      .mutateAsync(subnet)
      .then((result) => {
        useNotifications.getState().updateNotification(pendingId, {
          type: 'success',
          title: 'LAN scan complete',
          message: `Found ${result.found} service${
            result.found === 1 ? '' : 's'
          } and added ${result.added} new.`,
          pending: false,
        });
      })
      .catch(() => {
        // The api-client interceptor already surfaces the error as a toast;
        // clear the in-progress notification so its spinner doesn't linger.
        useNotifications.getState().dismissNotification(pendingId);
      });
  };

  const apps = useMemo(() => filterApps(data ?? [], query), [data, query]);
  const hasQuery = query.trim().length > 0;

  // The colors the cards on the grid are wearing, whether the search hides them or not: a shortcut
  // being added starts in the color furthest from all of these.
  const gridColors = useMemo(
    () => (data ?? []).map((app) => app.color),
    [data],
  );

  return (
    // The shell is exactly viewport-height: the header stays pinned and the
    // apps panel below it scrolls, so the page itself never gets a scrollbar.
    <div className="flex h-screen flex-col bg-background">
      <header className="border-b border-border bg-header text-header-foreground">
        <div className="mx-auto grid max-w-7xl grid-cols-[1fr_auto_1fr] items-center gap-3 px-6 py-4">
          <div aria-hidden="true" />
          <SearchBar
            variant="header"
            value={query}
            onChange={setQuery}
            label="Search apps"
            placeholder="Search apps…"
            className="w-56 sm:w-64"
          />
          <div aria-hidden="true" />
        </div>
      </header>

      <LogsDialog
        open={logsOpen}
        title="Docker UI logs"
        scope="dashboard"
        fetchLogs={getLogs}
        onClose={() => setLogsOpen(false)}
      />

      <ShortcutDialog
        open={shortcutOpen}
        app={null}
        // The colors a new shortcut must not look like: every card the grid is showing.
        takenColors={gridColors}
        onClose={() => setShortcutOpen(false)}
      />

      <RenameDialog
        open={renameOpen}
        currentName={settings?.name ?? 'Docker UI'}
        onClose={() => setRenameOpen(false)}
      />

      <HiddenAppsDialog
        open={hiddenAppsOpen}
        onClose={() => setHiddenAppsOpen(false)}
      />

      <LanScanDialog
        open={lanScanOpen}
        onScan={runScanLan}
        onClose={() => setLanScanOpen(false)}
      />

      <AuthStatusDialog
        open={authStatusOpen}
        onClose={() => setAuthStatusOpen(false)}
      />

      <DashboardMenu
        // The whole area below the header (cards, gaps, and empty space)
        // is the dashboard menu's trigger zone. min-h-0 lets it shrink to the
        // remaining viewport height so the panel inside can scroll on its own.
        className="min-h-0 flex-1"
        onAddShortcut={() => setShortcutOpen(true)}
        onScanLan={() => setLanScanOpen(true)}
        isScanningLan={scanLan.isPending}
        onViewLogs={() => setLogsOpen(true)}
        onRename={() => setRenameOpen(true)}
        onViewHiddenApps={() => setHiddenAppsOpen(true)}
        onAuthentication={() => setAuthStatusOpen(true)}
      >
        <main
          // The panel spans the full width as the apps area's scroll container,
          // so its scrollbar hugs the window's right edge (the content inside
          // keeps its own centered max-width). The bottom breathing room is a
          // margin, which browsers leave out of a scroll container's overflow:
          // the scrollbar appears only when a row of apps doesn't fully fit,
          // not when the padding below the last row would.
          className={cn(
            'h-full overflow-y-auto',
            // The content fades in once the apps finish loading, so the page
            // settles gently instead of popping in.
            !isPending && 'animate-fade-in',
          )}
        >
          <div className="mx-auto mb-8 max-w-7xl px-6 pt-8">
            {isPending ? (
              <div className="flex justify-center py-24">
                <Spinner size="xl" />
              </div>
            ) : isError ? (
              <div className="flex flex-col items-center gap-4 py-24 text-center">
                <Logo className="size-10 text-muted-foreground" />
                <p className="text-sm text-muted-foreground">
                  Could not load apps. Is the Docker daemon reachable?
                </p>
                <button
                  type="button"
                  onClick={() => void refetch()}
                  className="rounded-md bg-primary px-4 py-2 text-sm font-medium text-primary-foreground transition-colors hover:bg-primary/90"
                >
                  Retry
                </button>
              </div>
            ) : apps.length === 0 ? (
              <div className="flex flex-col items-center gap-2 py-24 text-center text-muted-foreground">
                <Logo className="size-10" />
                {hasQuery ? (
                  <p className="text-sm">
                    No apps match &ldquo;{query.trim()}&rdquo;.
                  </p>
                ) : (
                  <p className="text-sm">
                    No apps found. Start a Docker Compose stack to see it here.
                  </p>
                )}
              </div>
            ) : (
              <AppsGrid
                apps={apps}
                onInteractApp={(key) => void markAppSeen.mutate(key)}
                // Reordering a filtered subset would only pin that subset, so dragging
                // is enabled while the whole list is visible.
                onReorder={
                  hasQuery ? undefined : (keys) => void setOrder.mutate(keys)
                }
              />
            )}
          </div>
        </main>
      </DashboardMenu>
    </div>
  );
};
