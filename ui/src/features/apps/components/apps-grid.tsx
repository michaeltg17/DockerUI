import { useEffect, useMemo, useState, type DragEvent } from 'react';

import { duplicateTitleKeys } from '../card-key';
import type { App } from '../types';

import { AppCard } from './app-card';

type AppsGridProps = {
  apps: App[];
  /** Reports the first interaction with a card, clearing its 'new' tag. */
  onInteractApp: (key: string) => void;
  /** Persists a new full order of the visible card keys. When absent, dragging is disabled. */
  onReorder?: (keys: string[]) => void;
};

export const AppsGrid = ({ apps, onInteractApp, onReorder }: AppsGridProps) => {
  const [dragged, setDragged] = useState<string | null>(null);
  const [dragOrder, setDragOrder] = useState<App[] | null>(null);

  // A fresh app list (the server confirming a reorder, or a state push) replaces
  // the local drag order.
  useEffect(() => {
    setDragOrder(null);
  }, [apps]);

  // Two cards may legitimately show the same title (two projects named 'web',
  // the same workload in two namespaces, a shortcut named after a stack). Only
  // those cards get the key as a subtitle, so the common grid stays clean.
  const ambiguous = useMemo(() => duplicateTitleKeys(apps), [apps]);

  const list = dragOrder ?? apps;
  const reorderEnabled = onReorder !== undefined;

  // A card is dragged and addressed by its key: the only member that is unique.
  const handleDragStart = (
    event: DragEvent<HTMLButtonElement>,
    key: string,
  ) => {
    event.dataTransfer.effectAllowed = 'move';
    event.dataTransfer.setData('text/plain', key);
    setDragged(key);
  };

  const handleDragEnter = (key: string) => {
    if (dragged === null || dragged === key) {
      return;
    }

    setDragOrder((previous) => {
      const base = [...(previous ?? apps)];
      const fromIndex = base.findIndex((app) => app.key === dragged);
      const toIndex = base.findIndex((app) => app.key === key);

      if (fromIndex === -1 || toIndex === -1) {
        return previous;
      }

      const [moved] = base.splice(fromIndex, 1);
      base.splice(toIndex, 0, moved);
      return base;
    });
  };

  const handleDragEnd = () => {
    const from = dragged;
    setDragged(null);

    if (from === null || onReorder === undefined) {
      return;
    }

    const keys = (dragOrder ?? apps).map((app) => app.key);

    if (keys.some((key, index) => key !== apps[index]?.key)) {
      onReorder(keys);
    }
  };

  return (
    <div
      className="grid grid-cols-1 gap-2 xs:grid-cols-2 sm:grid-cols-3 md:grid-cols-4 lg:grid-cols-5 xl:grid-cols-6"
      onDragOver={(event) => {
        event.preventDefault();
        event.dataTransfer.dropEffect = 'move';
      }}
      onDrop={(event) => event.preventDefault()}
    >
      {list.map((app) => (
        <AppCard
          key={app.key}
          app={app}
          isNew={app.isNew}
          showKeyHint={ambiguous.has(app.key)}
          onInteract={() => onInteractApp(app.key)}
          draggable={reorderEnabled}
          isDragging={dragged === app.key}
          dragActive={dragged !== null}
          onDragStart={(event) => handleDragStart(event, app.key)}
          onDragEnter={() => handleDragEnter(app.key)}
          onDragEnd={handleDragEnd}
        />
      ))}
    </div>
  );
};
