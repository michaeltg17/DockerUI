import {
  EyeOff,
  Info,
  KeyRound,
  Palette,
  Pencil,
  Plus,
  Radar,
  RefreshCw,
  ScrollText,
} from 'lucide-react';
import { useState, type ReactNode } from 'react';

import { AppMenu, type AppMenuItem } from '@/components/ui/app-menu';
import { Spinner } from '@/components/ui/spinner';
import { useTheme } from '@/hooks/use-theme';
import { themes, type Theme } from '@/lib/theme';

import { restartSelf } from '../api/self-actions';
import { useSettings } from '../hooks/use-settings';

const themeLabels: Record<Theme, string> = {
  system: 'System',
  light: 'Light',
  dark: 'Dark',
  'dark-blue': 'Dark blue',
  docker: 'Docker',
};

const RESTART_TIMEOUT_MS = 120_000;
const RESTART_POLL_MS = 1_000;

/**
 * Prefix of the read-only line that names this build. The e2e suite addresses the item by
 * its full accessible name (`Version 0.1.0-beta.3`), so the shape of the label is a
 * contract, not styling.
 */
const versionLabel = (version: string) => `Version ${version}`;

type DashboardMenuProps = {
  onAddShortcut: () => void;
  onScanLan: () => void;
  isScanningLan: boolean;
  onViewLogs: () => void;
  onRename: () => void;
  onViewHiddenApps: () => void;
  /** Opens the read-only card describing how this dashboard authenticates. */
  onAuthentication: () => void;
  /** Extra classes for the wrapper that defines the menu's trigger zone. */
  className?: string;
  children: ReactNode;
};

export const DashboardMenu = ({
  onAddShortcut,
  onScanLan,
  isScanningLan,
  onViewLogs,
  onRename,
  onViewHiddenApps,
  onAuthentication,
  className,
  children,
}: DashboardMenuProps) => {
  const { theme, setTheme } = useTheme();
  const { data: settings } = useSettings();
  const [selfAction, setSelfAction] = useState<'restarting' | 'stopped' | null>(
    null,
  );

  const selfProject = settings?.self ?? null;

  const waitForDashboard = async () => {
    const deadline = Date.now() + RESTART_TIMEOUT_MS;

    // Wait for the dashboard to go down first, confirming the restart is underway.
    // Reloading while the API is still up would cancel the in-flight restart request
    // before it reaches the daemon.
    while (Date.now() < deadline) {
      let up = false;
      try {
        const response = await fetch('/api/settings', {
          cache: 'no-store',
        });

        up = response.ok;
      } catch {
        // Connection refused: the dashboard is down, as expected.
      }

      if (!up) break;

      await new Promise((resolve) => setTimeout(resolve, RESTART_POLL_MS));
    }

    // Wait for the dashboard to come back, then reload into the fresh instance.
    while (Date.now() < deadline) {
      try {
        const response = await fetch('/api/settings', {
          cache: 'no-store',
        });

        if (response.ok) {
          window.location.reload();
          return;
        }
      } catch {
        // The dashboard is still down; keep polling.
      }

      await new Promise((resolve) => setTimeout(resolve, RESTART_POLL_MS));
    }

    // The dashboard did not come back; offer the manual reload instead.
    setSelfAction('stopped');
  };

  const runRestart = () => {
    setSelfAction('restarting');
    // The dashboard goes down while this request is in flight, so the error is expected.
    void restartSelf().catch(() => undefined);
    void waitForDashboard();
  };

  // Not an action: a disabled line naming this build, so a deployment pinned to a beta image
  // can confirm the tag it pulled without going to the daemon. Absent only while the settings
  // request is still in flight.
  const versionItems: AppMenuItem[] = settings?.version
    ? [
        {
          id: 'version',
          label: versionLabel(settings.version),
          icon: <Info className="size-4" aria-hidden="true" />,
          disabled: true,
        },
      ]
    : [];

  const items: AppMenuItem[] = [
    {
      id: 'add-shortcut',
      label: 'Add shortcut',
      icon: <Plus className="size-4" aria-hidden="true" />,
      onSelect: onAddShortcut,
    },
    {
      id: 'scan-lan',
      label: 'Scan LAN',
      icon: <Radar className="size-4" aria-hidden="true" />,
      isLoading: isScanningLan,
      onSelect: onScanLan,
    },
    {
      id: 'view-logs',
      label: 'View logs',
      icon: <ScrollText className="size-4" aria-hidden="true" />,
      onSelect: onViewLogs,
    },
    {
      id: 'rename',
      label: 'Rename',
      icon: <Pencil className="size-4" aria-hidden="true" />,
      onSelect: onRename,
    },
    {
      id: 'hidden-apps',
      label: 'View hidden apps',
      icon: <EyeOff className="size-4" aria-hidden="true" />,
      onSelect: onViewHiddenApps,
    },
    {
      id: 'theme',
      label: 'Theme',
      icon: <Palette className="size-4" aria-hidden="true" />,
      children: themes.map((t) => ({
        id: `theme-${t}`,
        label: themeLabels[t],
        selected: theme === t,
        onSelect: () => setTheme(t),
      })),
    },
    {
      id: 'restart',
      label: 'Restart',
      icon: <RefreshCw className="size-4" aria-hidden="true" />,
      disabled: selfProject === null,
      onSelect: runRestart,
    },
    // Read-only: the credential belongs to the deployment, so this names the file
    // and the restart instead of offering to change the password here.
    {
      id: 'authentication',
      label: 'Authentication',
      icon: <KeyRound className="size-4" aria-hidden="true" />,
      onSelect: onAuthentication,
    },
    ...versionItems,
  ];

  return (
    <AppMenu label="Dashboard actions" items={items} className={className}>
      {children}

      {selfAction === 'restarting' && (
        <div className="fixed inset-0 z-50 flex flex-col items-center justify-center gap-4 bg-background/80 backdrop-blur-sm">
          <Spinner size="xl" />
          <p className="text-sm text-muted-foreground">Restarting dashboard…</p>
        </div>
      )}

      {selfAction === 'stopped' && (
        <div className="fixed inset-0 z-50 flex flex-col items-center justify-center gap-4 bg-background/80 backdrop-blur-sm">
          <p className="text-sm text-muted-foreground">
            Dashboard stopped. Start its container to continue.
          </p>
          <button
            type="button"
            onClick={() => window.location.reload()}
            className="rounded-md bg-primary px-4 py-2 text-sm font-medium text-primary-foreground transition-colors hover:bg-primary/90"
          >
            Reload
          </button>
        </div>
      )}
    </AppMenu>
  );
};
