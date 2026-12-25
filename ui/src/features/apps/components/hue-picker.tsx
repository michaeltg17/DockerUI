import { Check } from 'lucide-react';

import { Button } from '@/components/ui/button';
import { cn } from '@/utils/cn';
import { readableTileTextColor } from '@/utils/color';

import { HueChoices } from '../hue-choice';

type HuePickerProps = {
  /**
   * The color the card would get, spelled as the settings file spells it: a hue is what the person
   * chose, null is 'Auto' — no color of its own, so the card keeps the one the dashboard derives from
   * its identity.
   */
  selected: number | null;
  /** A swatch, or 'Auto'. */
  onSelect: (hue: number | null) => void;
  /**
   * When absent there is no 'Auto' to offer. Only a card that exists has a color the dashboard derives
   * for it, so the dialog that creates one always chooses a color itself — and the tile above shows
   * that color, which is what the card will be wearing the moment it appears.
   */
  onAuto?: () => void;
};

// The same tile color the grid paints (AppIcon), so a swatch is the color the card gets, not an
// impression of it.
const TileSaturation = 0.6;
const TileLightness = 0.55;

const tileColor = (hue: number) =>
  `hsl(${hue} ${TileSaturation * 100}% ${TileLightness * 100}%)`;

/**
 * The row of colors both dialogs offer. The current answer is marked here the way it is marked in the
 * icon picker, so the same accent means 'this is what the card says' in one place and the next.
 */
export const HuePicker = ({ selected, onSelect, onAuto }: HuePickerProps) => (
  <div className="flex flex-col gap-1.5 text-sm">
    <span className="font-medium">Color</span>

    <div
      role="group"
      aria-label="Card color"
      className="flex flex-wrap items-center gap-1.5"
    >
      {HueChoices.map((hue) => (
        <button
          key={hue}
          type="button"
          title={`${hue}°`}
          aria-label={`Color ${hue}`}
          aria-pressed={selected === hue}
          onClick={() => onSelect(hue)}
          className={cn(
            'flex size-5 items-center justify-center rounded-full transition-shadow focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-hidden',
            selected === hue
              ? 'ring-2 ring-primary ring-offset-2 ring-offset-background'
              : 'hover:ring-1 hover:ring-ring',
          )}
          style={{ backgroundColor: tileColor(hue) }}
        >
          {selected === hue && (
            <Check
              className="size-3"
              aria-hidden="true"
              style={{
                color: readableTileTextColor(
                  hue,
                  TileSaturation,
                  TileLightness,
                ),
              }}
            />
          )}
        </button>
      ))}

      {onAuto && (
        <Button
          type="button"
          variant="outline"
          aria-pressed={selected === null}
          className={cn(
            selected === null && 'bg-accent text-accent-foreground',
          )}
          title={
            selected === null
              ? 'This card uses the color the dashboard derives for it'
              : 'Use the color the dashboard derives for this card'
          }
          onClick={() => onAuto()}
        >
          Auto
        </Button>
      )}
    </div>

    <p className="text-xs text-muted-foreground">
      {onAuto
        ? 'Auto takes the color back: the card keeps the one the dashboard chose for it.'
        : 'A new card starts in a color none of the other cards here has.'}
    </p>
  </div>
);
