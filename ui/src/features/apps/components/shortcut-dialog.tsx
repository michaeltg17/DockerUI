import { useRef, useState, type FormEvent } from 'react';

import { Button } from '@/components/ui/button';
import { Dialog } from '@/components/ui/dialog';
import { ErrorSlot } from '@/components/ui/error-slot';
import { FieldError } from '@/components/ui/field-error';
import { Input } from '@/components/ui/input';
import { getErrorMessage } from '@/lib/api-client';
import { hasUrlScheme, isValidUrl, normalizeUrl } from '@/lib/url';

import { useSetAppSettings } from '../hooks/use-apps';
import {
  useAddShortcut,
  useIcons,
  useUpdateShortcut,
} from '../hooks/use-shortcuts';
import { farthestHue } from '../hue-choice';
import type { App, Shortcut } from '../types';

import { AppIcon } from './app-icon';
import { HuePicker } from './hue-picker';
import { IconPickerDialog } from './icon-picker-dialog';

type ShortcutDialogProps = {
  open: boolean;
  /**
   * The shortcut's card to edit, or null to create one. A shortcut is a card like any other, so the
   * dialog works from the card: its name, link and icon are the shortcut record, its color is the
   * card's setting, and creating one is the one moment that setting has no card to be written to yet.
   */
  app: App | null;
  /**
   * The colors the grid already shows. A card that does not exist yet has no color the dashboard has
   * resolved for it, so the dialog starts from the one farthest from all of these: the new card cannot
   * look like its neighbours, which is what makes it findable in the grid. Only read while creating —
   * a card that exists already has a color, and the form starts from that.
   */
  takenColors?: readonly number[];
  onClose: () => void;
};

type ShortcutValidation = {
  name: string | null;
  url: string | null;
};

/** Single source of truth for the dialog's field validation. */
const validateShortcut = (name: string, url: string): ShortcutValidation => ({
  name: name.trim() ? null : 'Enter a name.',
  url: isValidUrl(url)
    ? null
    : 'Enter a valid URL, e.g. https://example.com or obs://startstream.',
});

/** The record the dialog edits, read off the card the shortcut is. */
const shortcutOf = (app: App): Shortcut => ({
  name: app.name,
  icon: app.icon,
  url: app.url ?? '',
});

export const ShortcutDialog = ({
  open,
  app,
  takenColors,
  onClose,
}: ShortcutDialogProps) => {
  if (!open) return null;
  return (
    <ShortcutDialogForm app={app} takenColors={takenColors} onClose={onClose} />
  );
};

/**
 * Mounted fresh every time the dialog opens, so the fields, the saving flag
 * and the icon picker always start clean instead of leaking state from the
 * previous session (an async reset effect could race a fast re-open).
 */
const ShortcutDialogForm = ({
  app,
  takenColors = [],
  onClose,
}: Omit<ShortcutDialogProps, 'open'>) => {
  const isEditing = app !== null;
  const { data: icons = [] } = useIcons();
  const addShortcut = useAddShortcut();
  const updateShortcut = useUpdateShortcut();
  const setSettings = useSetAppSettings();

  const initial = app !== null ? shortcutOf(app) : null;
  const initialName = initial?.name ?? '';
  const initialIcon = initial?.icon ?? null;
  const initialUrl = initial?.url ?? '';

  // The color a card already shows is not a color its operator chose: it is what the dashboard
  // derives from the card's key. The form starts from what was chosen, so 'Auto' means what it says and
  // an untouched form writes no color. A card that does not exist yet has nothing derived to show, so
  // the dialog chooses one - once, on opening - and the preview tile paints exactly that, so nothing
  // shifts while the name is being typed.
  const [initialColor] = useState<number | null>(() =>
    app !== null ? app.colorOverride : farthestHue(takenColors),
  );
  const [color, setColor] = useState<number | null>(initialColor);

  const [name, setName] = useState(initialName);
  const [url, setUrl] = useState(initialUrl);
  const [icon, setIcon] = useState(initialIcon ?? '');
  const [pickerOpen, setPickerOpen] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [nameTouched, setNameTouched] = useState(false);
  const [urlTouched, setUrlTouched] = useState(false);

  const nameInputRef = useRef<HTMLInputElement>(null);

  const isSaving =
    addShortcut.isPending || updateShortcut.isPending || setSettings.isPending;

  const trimmedName = name.trim();
  const validation = validateShortcut(name, url);
  const canSave =
    validation.name === null && validation.url === null && !isSaving;

  // Anything that would survive a save differs from what was shown on open;
  // while that is the case the backdrop must not close the dialog and lose it.
  const dirty =
    trimmedName !== initialName.trim() ||
    url.trim() !== initialUrl.trim() ||
    (icon === '' ? null : icon) !== initialIcon ||
    color !== initialColor;

  // A field's message shows once the user has typed in it or left it, and keeps
  // showing (recomputed) until the value is valid; both fields validate together
  // instead of one at a time.
  const { name: nameError, url: urlError } = validation;
  const showNameError =
    (name !== initialName || nameTouched) && nameError !== null;
  const showUrlError = (url !== initialUrl || urlTouched) && urlError !== null;

  // A scheme-less url is stored with https prefixed, so show the result while
  // the user is deciding what to type instead of surprising them on save.
  const urlSchemeHint =
    url.trim() !== '' && !hasUrlScheme(url) && validation.url === null
      ? normalizeUrl(url)
      : null;

  const handleSubmit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!canSave) return;

    const shortcut: Shortcut = {
      name: trimmedName,
      icon: icon === '' ? null : icon,
      url: normalizeUrl(url),
    };

    try {
      if (app === null) {
        // The color goes with the link because there is no card to write it to yet: the card appears
        // in the same request, already wearing what was chosen here.
        await addShortcut.mutateAsync({ shortcut, color });
      } else {
        // A chosen color is a card setting, so it goes to the card-settings verb - and to the key the
        // card has now, before a rename: renaming a shortcut moves its settings entry with it.
        if (color !== initialColor) {
          await setSettings.mutateAsync({ key: app.key, settings: { color } });
        }
        await updateShortcut.mutateAsync({ name: initialName, shortcut });
      }
      onClose();
    } catch (submitError) {
      // The api-client interceptor also surfaces the error as a toast; the
      // dialog stays open so the user can fix the input and retry.
      setError(
        getErrorMessage(submitError, 'Could not save the shortcut. Try again.'),
      );
    }
  };

  return (
    <Dialog
      title={isEditing ? `Edit ${initialName}` : 'Add shortcut'}
      dirty={dirty}
      initialFocusRef={nameInputRef}
      onClose={onClose}
    >
      <form onSubmit={handleSubmit} className="flex flex-col gap-4 p-4">
        <button
          type="button"
          onClick={() => setPickerOpen(true)}
          aria-label="Choose icon"
          className="mx-auto rounded-2xl transition-shadow hover:ring-2 hover:ring-ring focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-hidden"
        >
          <AppIcon
            icon={icon === '' ? null : icon}
            name={trimmedName || '?'}
            // The tile always shows the color the card would get: the one chosen here, or for an
            // existing card on 'Auto' the one the dashboard derives for it.
            hue={color ?? app?.color}
            className="size-24 text-3xl"
          />
        </button>

        <label className="flex flex-col gap-1.5 text-sm">
          <span className="font-medium">Name</span>
          <Input
            ref={nameInputRef}
            type="text"
            required
            aria-label="Name"
            aria-invalid={showNameError}
            value={name}
            onChange={(event) => {
              setName(event.target.value);
              setError(null);
            }}
            onBlur={() => setNameTouched(true)}
            placeholder="e.g. GitHub"
          />
          <FieldError error={showNameError ? nameError : null} />
        </label>

        <label className="flex flex-col gap-1.5 text-sm">
          <span className="font-medium">URL</span>
          <Input
            type="text"
            inputMode="url"
            required
            aria-label="URL"
            aria-invalid={showUrlError}
            value={url}
            onChange={(event) => {
              setUrl(event.target.value);
              setError(null);
            }}
            onBlur={() => setUrlTouched(true)}
            placeholder="e.g. https://example.com, example.com or obs://startstream"
          />
          <FieldError
            error={showUrlError ? urlError : null}
            hint={urlSchemeHint ? `Will open as ${urlSchemeHint}` : null}
          />
        </label>

        <HuePicker
          selected={color}
          onSelect={setColor}
          // A card that exists has a color the dashboard derives for it, so 'Auto' has something to
          // mean; a card being created does not, and always leaves with a color of its own.
          onAuto={isEditing ? () => setColor(null) : undefined}
        />

        <div className="flex flex-col gap-2 pt-1">
          <ErrorSlot error={error} />

          <div className="flex justify-end gap-2">
            <Button type="button" variant="outline" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" disabled={!canSave} isLoading={isSaving}>
              {isEditing ? 'Save' : 'Create'}
            </Button>
          </div>
        </div>
      </form>

      {pickerOpen && (
        <IconPickerDialog
          icons={icons}
          selected={icon === '' ? null : icon}
          suggestion={{ cardName: trimmedName || initialName }}
          onSelect={(path) => {
            setIcon(path ?? '');
            setPickerOpen(false);
          }}
          onClose={() => setPickerOpen(false)}
        />
      )}
    </Dialog>
  );
};
