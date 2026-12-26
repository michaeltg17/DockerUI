import {
  EyeOff,
  Info,
  KeyRound,
  Palette,
  Plus,
  Radar,
  ScrollText,
} from 'lucide-react';
import { type ReactNode } from 'react';

import { AppMenu, type AppMenuItem } from '@/components/ui/app-menu';
import { useTheme } from '@/hooks/use-theme';
import { themes, type Theme } from '@/lib/theme';

import { useSettings } from '../hooks/use-settings';

const themeLabels: Record<Theme, string> = {
  system: 'System',
  light: 'Light',
  dark: 'Dark',
  'dark-blue': 'Dark blue',
  docker: 'Docker',
};

/**
 * Prefix of the read-only line that names this build. The e2e suite addresses the item by
 * its full accessible name (`Version 0.1.0-beta.3`), so the shape of the label is a
 * contract, not styling.
 */
const versionLabel = (version: string) => `Version ${version}`;

type DashboardMenuProps = {
  onAddShortcut: () => void;
  onOpenLanScanner: () => void;
  onViewLogs: () => void;
  onViewHiddenApps: () => void;
  /** Opens the read-only card describing how this dashboard authenticates. */
  onAuthentication: () => void;
  /** Extra classes for the wrapper that defines the menu's trigger zone. */
  className?: string;
  children: ReactNode;
};

export const DashboardMenu = ({
  onAddShortcut,
  onOpenLanScanner,
  onViewLogs,
  onViewHiddenApps,
  onAuthentication,
  className,
  children,
}: DashboardMenuProps) => {
  const { theme, setTheme } = useTheme();
  const { data: settings } = useSettings();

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
      label: 'LAN Scanner',
      icon: <Radar className="size-4" aria-hidden="true" />,
      onSelect: onOpenLanScanner,
    },
    {
      id: 'view-logs',
      label: 'View logs',
      icon: <ScrollText className="size-4" aria-hidden="true" />,
      onSelect: onViewLogs,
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
    // Read-only: the credential belongs to the deployment, so this names the file
    // and the container restart it needs instead of offering to change the password here.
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
    </AppMenu>
  );
};
