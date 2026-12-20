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

// Every card hue comes from the API (AppCatalog.IconHue, or a user-set Apps.<name>.Color
// override), so a hue is always known here. This is the fallback for the one case that
// has no card yet: the icon preview of a shortcut that is being created.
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
