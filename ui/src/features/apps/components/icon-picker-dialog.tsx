import { Check, Wand2 } from 'lucide-react';
import { useEffect, useMemo, useRef, useState } from 'react';

import { Button } from '@/components/ui/button';
import { Dialog } from '@/components/ui/dialog';
import { SearchBar } from '@/components/ui/search-bar';

import { useIconSuggestion } from '../hooks/use-shortcuts';

import { AppIcon } from './app-icon';

type IconPickerDialogProps = {
  icons: string[];
  selected: string | null;
  /**
   * When set, an 'Auto' button offers the icon the dashboard itself resolves
   * for this card name (and its container images), using the same catalogs as the apps.
   */
  suggestion?: { cardName: string; containerImages?: string[] };
  /**
   * When set, 'Auto' means "let the dashboard resolve this card's icon": it clears the override
   * instead of pinning the suggested path. An app card follows its runtime — its image and labels
   * decide its icon tomorrow as they do today — while a shortcut has no runtime to follow, so its
   * picker keeps pinning what Auto suggests.
   */
  onAuto?: () => void;
  onSelect: (icon: string | null) => void;
  onClose: () => void;
};

export const iconLabel = (path: string) => {
  const fileName = path.split('/').pop();
  return fileName ? fileName.replace(/\.[a-z0-9]+$/i, '') : path;
};

export const IconPickerDialog = ({
  icons,
  selected,
  suggestion,
  onAuto,
  onSelect,
  onClose,
}: IconPickerDialogProps) => {
  const [search, setSearch] = useState('');
  const searchRef = useRef<HTMLInputElement>(null);

  const { data: suggested, isFetching } = useIconSuggestion(
    suggestion?.cardName ?? '',
    suggestion?.containerImages ?? [],
  );
  const autoIcon = suggested?.icon ?? null;

  // Whether this card currently follows its runtime: only an app card can ('Auto' clears the
  // override), and only when none is set. A shortcut's picker has no such state to show.
  const followsRuntime = onAuto !== undefined && selected === null;

  // The two state buttons are marked with the same accent the grid uses to mark a picked tile,
  // so the current answer is recognisable in one place and the next.
  const pressedClass = 'bg-accent text-accent-foreground';

  useEffect(() => {
    // The base dialog focuses the search box on open.
    searchRef.current?.focus();
  }, []);

  const visibleIcons = useMemo(() => {
    const query = search.trim().toLowerCase();
    if (query.length === 0) return icons;
    return icons.filter((path) =>
      iconLabel(path).toLowerCase().includes(query),
    );
  }, [icons, search]);

  return (
    <Dialog
      title="Choose an icon"
      layered
      onClose={onClose}
      className="flex max-h-[80vh] max-w-2xl flex-col"
    >
      <div className="flex items-center gap-2 border-b border-border p-3">
        <SearchBar
          ref={searchRef}
          value={search}
          onChange={setSearch}
          label="Search icons by name"
          className="min-w-0 flex-1"
        />
        {suggestion && (
          <Button
            type="button"
            variant="outline"
            aria-pressed={followsRuntime}
            className={followsRuntime ? pressedClass : undefined}
            disabled={onAuto === undefined && autoIcon === null}
            title={
              onAuto === undefined
                ? autoIcon !== null
                  ? `Use the ${iconLabel(autoIcon)} icon`
                  : isFetching
                    ? 'Checking for a matching icon…'
                    : 'No icon matches this name'
                : followsRuntime
                  ? 'This card uses the icon the dashboard resolves for it'
                  : 'Use the icon the dashboard resolves for this card'
            }
            onClick={() => {
              if (onAuto) {
                onAuto();
                return;
              }
              if (autoIcon !== null) onSelect(autoIcon);
            }}
          >
            {autoIcon !== null ? (
              <img
                src={autoIcon}
                alt=""
                className="size-4"
                aria-hidden="true"
              />
            ) : (
              <Wand2 className="size-4" aria-hidden="true" />
            )}
            Auto
          </Button>
        )}
        {/* A card's icon has three answers, and each one is marked where it is chosen: a tile
            in the grid below is the icon that was picked, 'None' is the operator's own no icon,
            and 'Auto' is the card following what its runtime resolves. */}
        <Button
          type="button"
          variant="outline"
          aria-pressed={selected === ''}
          className={selected === '' ? pressedClass : undefined}
          onClick={() => onSelect(null)}
        >
          None
        </Button>
      </div>

      <div className="grid flex-1 grid-cols-3 content-start gap-2 overflow-auto p-4 sm:grid-cols-4">
        {visibleIcons.map((path) => (
          <button
            key={path}
            type="button"
            onClick={() => onSelect(path)}
            title={iconLabel(path)}
            className="relative flex flex-col items-center gap-2 rounded-lg p-2 transition-colors hover:bg-accent focus-visible:ring-1 focus-visible:ring-ring focus-visible:outline-hidden"
          >
            <AppIcon
              icon={path}
              name={iconLabel(path)}
              className="size-24 text-3xl"
            />
            <span className="max-w-full truncate text-xs text-muted-foreground">
              {iconLabel(path)}
            </span>
            {selected === path && (
              <span className="absolute top-1 right-1 flex size-5 items-center justify-center rounded-full bg-primary text-primary-foreground">
                <Check className="size-3" aria-hidden="true" />
              </span>
            )}
          </button>
        ))}
        {visibleIcons.length === 0 && (
          <p className="col-span-full py-8 text-center text-sm text-muted-foreground">
            No icons match “{search.trim()}”.
          </p>
        )}
      </div>
    </Dialog>
  );
};
