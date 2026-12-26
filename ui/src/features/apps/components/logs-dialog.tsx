import { RefreshCw, Search } from 'lucide-react';
import { useEffect, useState } from 'react';

import { Dialog } from '@/components/ui/dialog';
import { Spinner } from '@/components/ui/spinner';
import { cn } from '@/utils/cn';

import type { Logs } from '../api/get-logs';
import { useLogs } from '../hooks/use-logs';
import { isSearching, searchLogLines, sectionsToText } from '../log-lines';

import { LogTerminal } from './log-terminal';

type LogsDialogProps = {
  open: boolean;
  title: string;
  scope: string;
  fetchLogs: () => Promise<Logs>;
  onClose: () => void;
};

function extractErrorMessage(error: unknown): string {
  const data = (
    error as { response?: { data?: { detail?: unknown; message?: unknown } } }
  )?.response?.data;
  const detail = data?.detail ?? data?.message;
  return typeof detail === 'string' && detail.length > 0
    ? detail
    : 'Could not load logs.';
}

export const LogsDialog = ({
  open,
  title,
  scope,
  fetchLogs,
  onClose,
}: LogsDialogProps) => {
  const { data, isPending, isError, error, isFetching, refetch } = useLogs(
    open,
    scope,
    fetchLogs,
  );
  // The term this dialog is searched by. It is never sent to the api: it filters the
  // text that read already returned, so typing costs nothing and the read stays what
  // it was. It belongs to this opening of the dialog, not to the card.
  const [term, setTerm] = useState('');
  const searching = isSearching(term);

  // An open of the dialog starts unsearched, so a card's logs are not quietly filtered
  // by a term typed minutes ago.
  useEffect(() => {
    if (open) setTerm('');
  }, [open]);

  if (!open) return null;

  const logs = data?.available === false ? null : (data?.logs ?? null);
  const hasLogs = !isPending && !isError && logs !== null && logs.length > 0;
  const result =
    searching && logs !== null && logs.length > 0
      ? searchLogLines(logs, term)
      : null;

  // What a search leaves on the screen: the matching lines, each under the heading of the
  // unit it came from - which container an answer belongs to is part of the answer.
  const searchedText = result === null ? null : sectionsToText(result.sections);

  return (
    <Dialog
      title={title}
      onClose={onClose}
      className="flex max-h-[80vh] max-w-3xl flex-col"
      headerActions={
        // The logs are a point-in-time read of the daemon, not a stream, so a
        // manual refresh re-reads them while the dialog stays open.
        <button
          type="button"
          onClick={() => void refetch()}
          aria-label="Refresh"
          className="rounded-md p-1 text-muted-foreground transition-colors hover:bg-accent hover:text-accent-foreground focus-visible:ring-1 focus-visible:ring-ring focus-visible:outline-hidden"
        >
          <RefreshCw
            className={cn('size-4', isFetching && 'animate-spin')}
            aria-hidden="true"
          />
        </button>
      }
    >
      {hasLogs && (
        // shrink-0: this is the dialog's fixed part; on a short window it is the log
        // view that shrinks and scrolls.
        <div className="flex shrink-0 items-center gap-2 border-b border-border px-4 py-2">
          <Search
            className="size-4 shrink-0 text-muted-foreground"
            aria-hidden="true"
          />
          <input
            type="search"
            value={term}
            onChange={(event) => setTerm(event.target.value)}
            aria-label="Search logs"
            placeholder="Search these logs"
            className="h-8 w-full max-w-xs rounded-md border border-input bg-transparent px-2 text-sm outline-hidden placeholder:text-muted-foreground focus-visible:ring-1 focus-visible:ring-ring"
          />
          {searching && result !== null && (
            // role=status: the count answers a term as it is typed, and a person who
            // cannot see the list needs to hear that it changed.
            <span
              role="status"
              className="shrink-0 text-xs text-muted-foreground"
            >
              {result.matched === 0
                ? 'No matching lines'
                : `${result.matched} of ${result.total} lines`}
            </span>
          )}
        </div>
      )}
      {hasLogs && data?.truncated && (
        // The read is bounded by bytes, not lines (a line has no size), so an old part of the log is
        // missing by design - saying so is what makes the answer honest. It stays said whatever the
        // search field does: a search is a view over this same read.
        <p className="shrink-0 px-4 pt-2 text-xs text-muted-foreground">
          Older output was trimmed: this is the newest part of these logs.
        </p>
      )}
      <div className="min-h-0 flex-1 p-4">
        {isPending ? (
          <div className="flex justify-center py-16">
            <Spinner size="xl" />
          </div>
        ) : isError ? (
          <div className="flex flex-col items-center gap-4 py-12 text-center">
            <p className="text-sm text-muted-foreground">
              {extractErrorMessage(error)}
            </p>
            <button
              type="button"
              onClick={() => void refetch()}
              className="rounded-md bg-primary px-4 py-2 text-sm font-medium text-primary-foreground transition-colors hover:bg-primary/90"
            >
              Retry
            </button>
          </div>
        ) : data?.available === false ? (
          <p className="py-12 text-center text-sm text-muted-foreground">
            Logs are only available when the dashboard runs in a Docker
            container.
          </p>
        ) : result !== null ? (
          searchedText === null || searchedText.length === 0 ? (
            <p className="py-12 text-center text-sm text-muted-foreground">
              No line contains “{term.trim()}”. Clear the search to see the logs
              again.
            </p>
          ) : (
            <LogTerminal text={searchedText} />
          )
        ) : logs !== null && logs.length > 0 ? (
          <LogTerminal text={logs} />
        ) : (
          <p className="py-12 text-center text-sm text-muted-foreground">
            No logs yet.
          </p>
        )}
      </div>
    </Dialog>
  );
};
