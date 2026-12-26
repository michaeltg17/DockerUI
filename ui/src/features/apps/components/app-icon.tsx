import { Boxes } from 'lucide-react';
import { useEffect, useState } from 'react';

import { cn } from '@/utils/cn';
import { readableTileTextColor } from '@/utils/color';

type AppIconProps = {
  icon: string | null;
  name: string;
  /** A persisted icon hue; when set it wins over the neutral fallback. */
  hue?: number;
  className?: string;
};

// Every card hue comes from the API (AppCatalog.IconHue, or the Color a person chose for the card) and
// every dialog paints from a color it has on screen, so a hue is always known here. This is the last
// resort for a caller that has none - and a color nobody chose should not look like a decision, which
// is why it is neutral rather than one of the picker's.
const NeutralHue = 222;

// The initials tile's background; the tile text color is derived from it
// (readableTileTextColor in utils/color).
const TileSaturation = 0.6;
const TileLightness = 0.55;

const getInitials = (name: string) =>
  name
    .split(/[\s._/-]+/)
    .filter(Boolean)
    .slice(0, 2)
    .map((part) => part[0]?.toUpperCase())
    .join('');

export const AppIcon = ({ icon, name, hue, className }: AppIconProps) => {
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    setFailed(false);
  }, [icon]);

  if (icon && !failed) {
    return (
      <img
        src={icon}
        alt=""
        loading="lazy"
        onError={() => setFailed(true)}
        className={cn('rounded-2xl object-cover', className)}
      />
    );
  }

  const initials = getInitials(name);
  const resolvedHue = hue ?? NeutralHue;

  return (
    <div
      className={cn(
        'flex items-center justify-center rounded-2xl font-semibold',
        className,
      )}
      // The hue this tile is painted with, named rather than only shown: the color a card wears is a
      // property of the card (the one a person chose or the one the dashboard derived), and the grid
      // already names the rest of what a card is (data-state, data-card-key).
      data-hue={resolvedHue}
      style={{
        backgroundColor: `hsl(${resolvedHue} ${TileSaturation * 100}% ${TileLightness * 100}%)`,
        color: readableTileTextColor(
          resolvedHue,
          TileSaturation,
          TileLightness,
        ),
      }}
    >
      {initials ? initials : <Boxes className="size-6" aria-hidden="true" />}
    </div>
  );
};
