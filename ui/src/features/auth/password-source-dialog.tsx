import { Button } from '@/components/ui/button';
import { Dialog } from '@/components/ui/dialog';

type PasswordSourceDialogProps = {
  open: boolean;
  onClose: () => void;
};

const codeClass =
  'rounded-sm bg-accent px-1 py-0.5 font-mono text-xs text-accent-foreground';

/**
 * Explains why a forgotten password is replaced rather than recovered: the
 * credential is a file the deployment owns, and the dashboard only reads it.
 * Offered from the login page, where the reader is the person who cannot get
 * in - so the steps are written for whoever can edit the file.
 */
export const PasswordSourceDialog = ({
  open,
  onClose,
}: PasswordSourceDialogProps) => {
  if (!open) return null;

  return (
    <Dialog title="The dashboard password" onClose={onClose}>
      <div className="flex flex-col gap-3 p-4 text-sm">
        <p>
          The password belongs to the person who set this dashboard up: it is a
          file the dashboard reads when it starts, and it never stores or
          changes it.
        </p>

        <ol className="list-decimal space-y-1 pl-5">
          <li>
            Replace that file’s contents, or point{' '}
            <code className={codeClass}>DockerUI:Auth:PasswordHashFile</code> at
            a different one.
          </li>
          <li>
            Restart the container — the credential is read when the dashboard
            boots.
          </li>
        </ol>

        <p>
          Changing the password signs everyone out, so a forgotten one is
          replaced, not recovered.
        </p>

        <div className="flex justify-end pt-1">
          <Button onClick={onClose}>Close</Button>
        </div>
      </div>
    </Dialog>
  );
};
