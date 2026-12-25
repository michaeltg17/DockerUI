import { useRef, useState, type FormEvent } from 'react';

import { Button } from '@/components/ui/button';
import { Dialog } from '@/components/ui/dialog';
import { ErrorSlot } from '@/components/ui/error-slot';
import { FieldError } from '@/components/ui/field-error';
import { Input } from '@/components/ui/input';
import { getErrorMessage } from '@/lib/api-client';
import { isValidUrl, normalizeUrl } from '@/lib/url';

import { useSetAppSettings } from '../hooks/use-apps';
import { useIcons } from '../hooks/use-shortcuts';
import type { App } from '../types';

import { AppIcon } from './app-icon';
import { HuePicker } from './hue-picker';
import { IconPickerDialog } from './icon-picker-dialog';

type EditAppDialogProps = {
  open: boolean;
  app: App | null;
  onClose: () => void;
};

// The url is optional (empty auto-detects); when present it must be valid.
const isSaveableUrl = (value: string) =>
  value.trim().length === 0 || isValidUrl(value);

export const EditAppDialog = ({ open, app, onClose }: EditAppDialogProps) => {
  if (!open || app === null) return null;
  return <EditAppDialogForm app={app} onClose={onClose} />;
};

/**
 * Mounted fresh every time the dialog opens, so the fields, the saving flag
 * and the icon picker always start clean instead of leaking state from the
 * previous session (an async reset effect could race a fast re-open).
 */
const EditAppDialogForm = ({
  app,
  onClose,
}: {
  app: App;
  onClose: () => void;
}) => {
  const { data: icons = [] } = useIcons();
  const setSettings = useSetAppSettings();

  const [displayName, setDisplayName] = useState(app.displayName);
  // The form starts from what the operator set, never from what the card shows: an icon or url the
  // runtime resolved has no override, and prefilling one would pin it on the first plain save.
  const [icon, setIcon] = useState<string | null>(app.iconOverride);
  const [url, setUrl] = useState(app.urlOverride ?? '');
  // Same for the color: what is shown may be the hue the dashboard derives from the card's identity,
  // and 'Auto' has to be able to say 'that one, and nothing of mine'.
  const [color, setColor] = useState<number | null>(app.colorOverride);
  const [pickerOpen, setPickerOpen] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const nameInputRef = useRef<HTMLInputElement>(null);

  const isSaving = setSettings.isPending;

  const canSave = isSaveableUrl(url) && !isSaving;

  // An empty url is allowed (auto-detect); only a non-empty invalid one is an error.
  const urlError = !isSaveableUrl(url)
    ? 'Enter a valid URL, e.g. https://example.com.'
    : null;

  // The tile previews what the grid would show: no override is the card's own resolved icon,
  // an explicit empty one is the initials tile, a path is that icon; and the color chosen here,
  // or the one the card derives while 'Auto' stands.
  const previewIcon = icon === null ? app.icon : icon === '' ? null : icon;

  // Anything that would survive a save differs from what was shown on open;
  // while that is the case the backdrop must not close the dialog and lose it.
  const dirty =
    displayName.trim() !== app.displayName.trim() ||
    url.trim() !== (app.urlOverride ?? '') ||
    icon !== app.iconOverride ||
    color !== app.colorOverride;

  const handleSubmit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!canSave) return;

    try {
      await setSettings.mutateAsync({
        key: app.key,
        settings: {
          displayName: displayName.trim(),
          // Sent as the form holds it: null is 'let the dashboard resolve this', empty is the
          // operator's own 'no icon', a path is that icon.
          icon,
          url: url.trim().length === 0 ? null : normalizeUrl(url),
          // A hue is what was chosen; null is 'Auto' and gives the card back the color the
          // dashboard derives from its identity.
          color,
        },
      });
      onClose();
    } catch (submitError) {
      // The api-client interceptor also surfaces the error as a toast; the
      // dialog stays open so the user can fix the input and retry.
      setError(
        getErrorMessage(submitError, 'Could not save the app. Try again.'),
      );
    }
  };

  return (
    <Dialog
      title={`Edit ${app.displayName}`}
      dirty={dirty}
      initialFocusRef={nameInputRef}
      onClose={onClose}
    >
      <form onSubmit={handleSubmit} className="flex flex-col gap-4 p-4">
        <div className="flex gap-3">
          <button
            type="button"
            onClick={() => setPickerOpen(true)}
            aria-label="Choose icon"
            className="shrink-0 self-start rounded-2xl transition-shadow hover:ring-2 hover:ring-ring focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-hidden"
          >
            <AppIcon
              icon={previewIcon}
              name={displayName.trim() || app.name}
              hue={color ?? app.color}
              className="size-16 text-xl"
            />
          </button>

          <div className="flex min-w-0 flex-1 flex-col gap-4">
            <label className="flex flex-col gap-1.5 text-sm">
              <span className="font-medium">Name</span>
              <Input
                ref={nameInputRef}
                type="text"
                value={displayName}
                onChange={(event) => {
                  setDisplayName(event.target.value);
                  setError(null);
                }}
                placeholder={app.name}
              />
            </label>

            <label className="flex flex-col gap-1.5 text-sm">
              <span className="font-medium">URL</span>
              <Input
                type="text"
                inputMode="url"
                aria-invalid={urlError !== null}
                value={url}
                onChange={(event) => {
                  setUrl(event.target.value);
                  setError(null);
                }}
                // Left empty while the card has no url override, with the address it opens shown
                // as the hint: clearing the field is the way back to that, not a hidden default.
                placeholder={app.url ?? 'Auto-detected'}
              />
              <FieldError error={urlError} />
            </label>

            {/* The color a card shows is either its operator's choice or the one the dashboard derives
                from the card's identity, and 'Auto' is the way back to the second. */}
            <HuePicker
              selected={color}
              onSelect={setColor}
              onAuto={() => setColor(null)}
            />
          </div>
        </div>

        <div className="flex flex-col gap-2 pt-1">
          <ErrorSlot error={error} />

          <div className="flex justify-end gap-2">
            <Button type="button" variant="outline" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" disabled={!canSave} isLoading={isSaving}>
              Save
            </Button>
          </div>
        </div>
      </form>

      {pickerOpen && (
        <IconPickerDialog
          icons={icons}
          selected={icon}
          suggestion={{
            cardName: displayName.trim() || app.name,
            containerImages: app.services
              .map((service) => service.image)
              .filter((image): image is string => image !== null),
          }}
          onAuto={() => {
            setIcon(null);
            setPickerOpen(false);
          }}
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
