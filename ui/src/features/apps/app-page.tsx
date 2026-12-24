import { useMemo, useState } from 'react';

import { Logo } from '@/components/ui/logo';
import { SearchBar } from '@/components/ui/search-bar';
import { Spinner } from '@/components/ui/spinner';
import { AuthStatusDialog, useAuth } from '@/features/auth';
import { cn } from '@/utils/cn';

import { getLogs } from './api/get-logs';
import { AppsGrid } from './components/apps-grid';
import { DashboardMenu } from './components/dashboard-menu';
import { HiddenAppsDialog } from './components/hidden-apps-dialog';
import { LanScanDialog } from './components/lan-scan-dialog';
import { LogsDialog } from './components/logs-dialog';
import { ShortcutDialog } from './components/shortcut-dialog';
import { filterApps } from './filter-apps';
import { useApps, useMarkAppSeen, useSetAppOrder } from './hooks/use-apps';
import { useAppsHub } from './hooks/use-apps-hub';

export const AppsPage = () => {
  const { data, isPending, isError, refetch } = useApps();
  const markAppSeen = useMarkAppSeen();
  const setOrder = useSetAppOrder();
  const sessionIsBeingChecked = useAuth((auth) => auth.state) === 'checking';
  const [query, setQuery] = useState('');
  const [logsOpen, setLogsOpen] = useState(false);
  const [shortcutOpen, setShortcutOpen] = useState(false);
  const [hiddenAppsOpen, setHiddenAppsOpen] = useState(false);
  const [lanScanOpen, setLanScanOpen] = useState(false);
  const [authStatusOpen, setAuthStatusOpen] = useState(false);

  useAppsHub();

  const apps = useMemo(() => filterApps(data ?? [], query), [data, query]);
  const hasQuery = query.trim().length > 0;

  // The panel's loading state, which the top bar does not wait for. A failed apps request while the
  // session check is still open says nothing about the daemon - what is unknown is the sign-in, not
  // Docker - so the panel keeps its spinner until the check answers, and that answer either fills
  // this panel with cards or replaces the page with the login form.
  const isBooting = isPending || (sessionIsBeingChecked && isError);

  // The colors the cards on the grid are wearing, whether the search hides them or not: a shortcut
  // being added starts in the color furthest from all of these.
  const gridColors = useMemo(
    () => (data ?? []).map((app) => app.color),
    [data],
  );

  return (
    // The shell is exactly viewport-height: the apps panel scrolls and the header stays pinned at the
    // top of that scroll, so the page itself never gets a scrollbar. The bar is inside the panel it
    // sits over rather than beside it, so a row of cards travels *behind* it instead of being cut off
    // at its edge.
    <div className="flex h-screen flex-col bg-background">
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

      <HiddenAppsDialog
        open={hiddenAppsOpen}
        onClose={() => setHiddenAppsOpen(false)}
      />

      <LanScanDialog open={lanScanOpen} onClose={() => setLanScanOpen(false)} />

      <AuthStatusDialog
        open={authStatusOpen}
        onClose={() => setAuthStatusOpen(false)}
      />

      <DashboardMenu
        // The cards, the gaps between them and the empty space are what answer a right-click with
        // the dashboard menu. The bar at the top of this area is its own surface and stops that
        // event (below), so what a person opens the menu on is the area under the bar - exactly the
        // surface that was left when the bar stood outside this scroll container.
        // min-h-0 lets it shrink to the remaining viewport height so the panel inside can scroll
        // on its own.
        className="min-h-0 flex-1"
        onAddShortcut={() => setShortcutOpen(true)}
        onOpenLanScanner={() => setLanScanOpen(true)}
        onViewLogs={() => setLogsOpen(true)}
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
          //
          // The bar pinned at its top is inside this scroll container, so anything the browser
          // scrolls into view - keyboard focus, in-page find, scrollIntoView - is asked to stop
          // below that bar rather than under it. This is the one place that length is stated, and it
          // is the first step above the bar's own height (py-4 around a 36px field): a taller bar
          // means a taller padding here, or a card lands behind the bar.
          className="h-full scroll-pt-20 overflow-y-auto"
        >
          <header
            // Pinned at the top of the panel it belongs to, and see-through: what a person has
            // scrolled past stays visible under the bar instead of ending at a hard edge. The theme's
            // own header color at 85% over a 4px backdrop blur is what keeps the field readable on
            // top of it - a fully clear bar would put text under text.
            // A right-click on the bar stays the browser's (copy and paste in the field): the
            // dashboard menu answers only for the area under the bar.
            onContextMenu={(event) => event.stopPropagation()}
            className="sticky top-0 z-10 border-b border-border bg-header/85 text-header-foreground backdrop-blur-sm"
          >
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

          <div
            className={cn(
              'mx-auto mb-8 max-w-7xl px-6 pt-8',
              // The content fades in once the apps finish loading, so the page settles gently instead
              // of popping in. The bar above it is not part of that: it is there from the first
              // paint, whatever the session check and the app list answer.
              !isBooting && 'animate-fade-in',
            )}
          >
            {isBooting ? (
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
                  <p className="text-sm">No apps match “{query.trim()}”.</p>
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
