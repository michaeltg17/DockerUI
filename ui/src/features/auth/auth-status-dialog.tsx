import { Button } from '@/components/ui/button';
import { Dialog } from '@/components/ui/dialog';

import { useAuth } from './use-auth';

type AuthStatusDialogProps = {
  open: boolean;
  onClose: () => void;
};

const codeClass =
  'rounded bg-accent px-1 py-0.5 font-mono text-xs text-accent-foreground';

/**
 * What the dashboard knows about its own authentication, read-only: the mode,
 * the file the credential came from, and the work factor a sign-in is checked
 * with. There is no field here on purpose - the credential is the deployment's,
 * so the card names the file and the restart instead of offering to change it.
 */
export const AuthStatusDialog = ({ open, onClose }: AuthStatusDialogProps) => {
  const status = useAuth((auth) => auth.status);
  if (!open) return null;

  return (
    <Dialog title="Authentication" onClose={onClose}>
      <div className="flex flex-col gap-3 p-4 text-sm">
        {status === null ? (
          <p>
            The dashboard has not reported how it authenticates yet. Reload the
            page to ask it again.
          </p>
        ) : status.mode === 'open' ? (
          <>
            <p>This dashboard is open to anyone who can reach it.</p>

            <p>To ask people for a password instead:</p>

            <ol className="list-decimal space-y-1 pl-5">
              <li>
                Set <code className={codeClass}>DockerUI:Auth.Mode</code> to{' '}
                <code className={codeClass}>password</code> in the settings
                file.
              </li>
              <li>
                Point <code className={codeClass}>PasswordFile</code> at a file
                holding the password, or{' '}
                <code className={codeClass}>AdminPasswordHashFile</code> at a
                file holding its hash.
              </li>
              <li>Restart the container.</li>
            </ol>
          </>
        ) : (
          <>
            <p>
              This dashboard asks everyone who reaches it for a password. It
              reads the credential at startup and never stores or changes it.
            </p>

            <ul className="list-disc space-y-1 pl-5">
              <li>
                {status.source === 'hashFile' ? (
                  <>
                    Sign-ins are checked against the hash in{' '}
                    <code className={codeClass}>{status.credential?.path}</code>
                    .
                  </>
                ) : (
                  <>
                    The password is read from{' '}
                    <code className={codeClass}>{status.credential?.path}</code>
                    .
                  </>
                )}
              </li>
              {status.credential !== null && (
                <li>
                  Checked with {status.credential.algorithm} at m=
                  {status.credential.memorySizeKiB} KiB, t=
                  {status.credential.iterations}, p=
                  {status.credential.parallelism}.
                </li>
              )}
            </ul>

            <p>To change the password:</p>

            <ol className="list-decimal space-y-1 pl-5">
              <li>Replace that file with the new credential.</li>
              <li>
                Restart the container. Changing the credential signs everyone
                out &mdash; a session behind the old one stops counting.
              </li>
            </ol>

            {status.source === 'hashFile' && (
              <p>
                A hash for a new password comes from the dashboard image itself:
                the <code className={codeClass}>--hash-password</code> command
                prints one for the password it reads on stdin.
              </p>
            )}
          </>
        )}

        <div className="flex justify-end pt-1">
          <Button onClick={onClose}>Close</Button>
        </div>
      </div>
    </Dialog>
  );
};
