import type { ITheme, Terminal as XtermTerminal } from '@xterm/xterm';
import { useEffect, useRef, useState } from 'react';

/**
 * The log view: a terminal.
 *
 * A container's log is not text-only - a program that redraws one status line (a throbber, a
 * progress bar) writes its frames with `\r` and `ESC[2K` and never a newline, so `docker logs` for
 * one such container is one line of many megabytes. Read into a `<pre>`, that is one unbreakable
 * word the browser lays out on the main thread, and the dialog never paints (issue #241). A
 * terminal is what shows the same bytes the way a TTY does: each redraw run collapses to the frame
 * that survives it. So the bytes are handed over unmodified - no server-side `\r` splitting, no
 * ANSI rewriting here - because the terminal is the renderer of record.
 *
 * It is loaded only while a dialog is open, and only in its own chunk: the dashboard's bundle and
 * the Lighthouse budget for the dashboard route stay what they were.
 */

/** Lines a terminal keeps above its screen. Enough to scroll back through a restart, bounded so a long log cannot grow the page without limit. */
const scrollbackLines = 2000;

/** The dialog's text size: the same size the log text had as a `<pre>`. */
const fontSizePx = 12;
const lineHeight = 1.35;
const fontFamily =
  "ui-monospace, SFMono-Regular, Menlo, Consolas, 'Liberation Mono', monospace";

type LogTerminalProps = {
  /** The log text, exactly as the read returned it. */
  text: string;
};

export const LogTerminal = ({ text }: LogTerminalProps) => {
  const hostRef = useRef<HTMLDivElement>(null);
  const terminalRef = useRef<XtermTerminal | null>(null);
  // The terminal exists once xterm has loaded and been opened in the host.
  const [ready, setReady] = useState(false);
  const [loadFailed, setLoadFailed] = useState(false);

  useEffect(() => {
    const host = hostRef.current;
    if (!host) return;

    let closed = false;
    let release: (() => void) | undefined;

    void Promise.all([
      import('@xterm/xterm'),
      import('@xterm/addon-fit'),
      import('@xterm/xterm/css/xterm.css'),
    ])
      .then(([{ Terminal }, { FitAddon }]) => {
        if (closed) return;

        const terminal = new Terminal({
          convertEol: true,
          disableStdin: true,
          cursorBlink: false,
          fontSize: fontSizePx,
          lineHeight,
          fontFamily,
          scrollback: scrollbackLines,
          theme: terminalTheme(),
        });
        const fit = new FitAddon();
        terminal.loadAddon(fit);
        terminal.open(host);
        fit.fit();

        // A dialog that is resized (or a window that is) re-wraps the text it holds.
        const observer = new ResizeObserver(() => fit.fit());
        observer.observe(host);

        terminalRef.current = terminal;
        release = () => {
          observer.disconnect();
          terminal.dispose();
          terminalRef.current = null;
        };
        setReady(true);
      })
      .catch(() => {
        if (!closed) setLoadFailed(true);
      });

    return () => {
      closed = true;
      release?.();
    };
  }, []);

  // The whole text each time it changes: a search is a different answer, not more lines on the end
  // of this one, and a terminal's own buffer is bottom-pinned, which is what the log view needs.
  useEffect(() => {
    const terminal = terminalRef.current;
    if (!ready || !terminal) return;

    terminal.reset();
    terminal.write(text);
    terminal.scrollToBottom();
  }, [ready, text]);

  if (loadFailed) {
    return (
      <p className="py-12 text-center text-sm text-muted-foreground">
        The log view could not be loaded. Reload the page to try again.
      </p>
    );
  }

  // A fixed height: the dialog is sized to its content, so a terminal that fills its parent would
  // be zero rows tall.
  return (
    <div
      ref={hostRef}
      data-testid="logs-terminal"
      className="h-[60vh] max-h-[70vh] min-h-64 w-full"
    />
  );
};

/**
 * The terminal wears the theme the page is wearing: a log view that is always black on white in a
 * dark dashboard is a window into someone else's settings.
 *
 * The tokens are HSL triplets (`--foreground: 210 40% 98%`), and a terminal wants hex colours, so
 * the browser resolves the colour and it is read back as rgb.
 */
const terminalTheme = (): ITheme => ({
  background: tokenColor('--background') ?? '#111111',
  foreground: tokenColor('--foreground') ?? '#d0d0d0',
  cursor: tokenColor('--primary') ?? '#d0d0d0',
  selectionBackground: tokenColor('--accent') ?? '#444444',
});

const tokenColor = (name: string): string | undefined => {
  const value = getComputedStyle(document.documentElement)
    .getPropertyValue(name)
    .trim();
  if (!value) return undefined;

  const probe = document.createElement('span');
  probe.style.color = value.includes('(') ? value : `hsl(${value})`;
  document.body.append(probe);
  const resolved = getComputedStyle(probe).color;
  probe.remove();

  return toHexColor(resolved) ?? resolved;
};

const toHexColor = (color: string): string | undefined => {
  const match = /^rgba?\(\s*(\d+)[,\s]+(\d+)[,\s]+(\d+)/u.exec(color);
  if (!match) return undefined;

  return `#${match
    .slice(1, 4)
    .map((part) => Number.parseInt(part, 10).toString(16).padStart(2, '0'))
    .join('')}`;
};
