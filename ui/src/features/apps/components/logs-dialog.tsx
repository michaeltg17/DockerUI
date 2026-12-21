import { RefreshCw, Search } from 'lucide-react';
import { Fragment, useEffect, useRef, useState } from 'react';

import { Dialog } from '@/components/ui/dialog';
import { Spinner } from '@/components/ui/spinner';
import { cn } from '@/utils/cn';

import type { Logs } from '../api/get-logs';
import { useLogs } from '../hooks/use-logs';
import {
  headingOf,
  highlightLine,
  isSearching,
  searchLogLines,
} from '../log-lines';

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
  const scrollRef = useRef<HTMLDivElement>(null);
  const contentRef = useRef<HTMLPreElement>(null);
  // The term this dialog is searched by. It is never sent to the api: it filters the
  // text that read already returned, so typing costs nothing and the read stays what
  // it was. It belongs to this opening of the dialog, not to the card.
  const [term, setTerm] = useState('');
  const searching = isSearching(term);
  // While true the view stays pinned to the newest lines; the user scrolling
  // up releases the pin so their position is respected.
  const stickToBottomRef = useRef(true);

  // Re-arm the pin and start an open of the dialog unsearched, so a freshly mounted
  // scroll area starts at the end and a card's logs are not quietly filtered by a
  // term typed minutes ago.
  useEffect(() => {
    if (open) {
      stickToBottomRef.current = true;
      setTerm('');
    }
  }, [open]);

  // Pin to the most recent lines as the content is laid out and grows. A
  // requestAnimationFrame covers the initial layout and a ResizeObserver
  // covers late reflows (font swap) and appended log lines.
  useEffect(() => {
    if (!open) return;

    const scroller = scrollRef.current;
    if (!scroller) return;

    const stick = () => {
      if (stickToBottomRef.current) scroller.scrollTop = scroller.scrollHeight;
    };
    stick();
    const frame = requestAnimationFrame(stick);

    const content = contentRef.current;
    if (!content) return () => cancelAnimationFrame(frame);

    const observer = new ResizeObserver(stick);
    observer.observe(content);
    return () => {
      cancelAnimationFrame(frame);
      observer.disconnect();
    };
  }, [open, data, term]);

  const releasePinIfScrolledUp = () => {
    const scroller = scrollRef.current;
    if (!scroller) return;
    stickToBottomRef.current =
      scroller.scrollTop + scroller.clientHeight >= scroller.scrollHeight - 4;
  };

  const search = (value: string) => {
    setTerm(value);
    // A search is a request for its newest answer, so the filtered view opens at the end.
    stickToBottomRef.current = true;
  };

  if (!open) return null;

  const logs = data?.available === false ? null : (data?.logs ?? null);
  const hasLogs = !isPending && !isError && logs !== null && logs.length > 0;
  const result =
    searching && logs !== null && logs.length > 0
      ? searchLogLines(logs, term)
      : null;

  // What a search leaves on the screen: the matching lines, each under the heading of the
  // unit it came from - which container an answer belongs to is part of the answer.
  const searchView = () =>
    result === null ? null : result.sections.length === 0 ? (
      <p className="py-12 text-center text-sm text-muted-foreground">
        No line contains &ldquo;{term.trim()}&rdquo;. Clear the search to see
        the logs again.
      </p>
    ) : (
      <pre
        ref={contentRef}
        className="whitespace-pre-wrap break-words font-mono text-xs leading-5"
      >
        {result.sections.map((section, sectionIndex) => (
          <Fragment key={sectionIndex}>
            {section.unit === null
              ? null
              : [...highlightLine(headingOf(section.unit), term), '\n']}
            {section.lines.map((line, lineIndex) => (
              <Fragment key={lineIndex}>
                {highlightLine(line, term)}
                {'\n'}
              </Fragment>
            ))}
            {'\n'}
          </Fragment>
        ))}
      </pre>
    );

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
          className="rounded-md p-1 text-muted-foreground transition-colors hover:bg-accent hover:text-accent-foreground focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring"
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
            onChange={(event) => search(event.target.value)}
            aria-label="Search logs"
            placeholder="Search these logs"
            className="h-8 w-full max-w-xs rounded-md border border-input bg-transparent px-2 text-sm outline-none focus-visible:ring-1 focus-visible:ring-ring"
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
      <div
        ref={scrollRef}
        onScroll={releasePinIfScrolledUp}
        className="overflow-auto p-4"
      >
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
          searchView()
        ) : logs !== null && logs.length > 0 ? (
          <pre
            ref={contentRef}
            className="whitespace-pre-wrap break-words font-mono text-xs leading-5"
          >
            {logs}
          </pre>
        ) : (
          <p className="py-12 text-center text-sm text-muted-foreground">
            No logs yet.
          </p>
        )}
      </div>
    </Dialog>
  );
};
