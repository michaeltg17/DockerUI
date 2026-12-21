import type { JSX } from 'react';

/**
 * The lines of a logs dialog, as the search field filters them.
 *
 * A card's logs arrive as one text: the api puts an `=== <unit> ===` line between the units behind
 * the card (`GetAppLogsEndpoint`, `KubernetesAppRuntime`), and that heading is what tells a person
 * which container a line came from. The search is done here, not at the api, because the answer
 * belongs to the text that is already on the screen: it re-filters as the term is typed, and the
 * read that produced the text is never changed by it (#240).
 */

/** The line that starts a unit's section, as the api writes it. */
const sectionLine = /^=== (.+) ===$/u;

/** A unit's lines, or the lines a read carries no heading for (the dashboard's own logs). */
export type LogSection = {
  unit: string | null;
  lines: string[];
};

export type LogSearchResult = {
  /** The sections to render, each holding only the lines the term leaves visible. */
  sections: LogSection[];
  /** The lines that contain the term — not the lines rendered, since a heading is kept as context too. */
  matched: number;
  /** Every line the read returned, headings included. */
  total: number;
};

/** The heading line the api writes for a unit, as it appears in the text. */
export const headingOf = (unit: string): string => `=== ${unit} ===`;

/** The text as sections. A section with no unit is what comes before the first heading. */
export const parseLogLines = (logs: string): LogSection[] => {
  const sections: LogSection[] = [{ unit: null, lines: [] }];

  for (const line of logs.split(/\r?\n/u)) {
    const heading = sectionLine.exec(line);
    if (heading) {
      sections.push({ unit: heading[1], lines: [] });
      continue;
    }

    sections[sections.length - 1].lines.push(line);
  }

  return sections;
};

/**
 * The lines a search shows: every line containing the term, plus the heading of the unit a matching
 * line belongs to, so an answer never loses the container it came from. A heading that matches on its
 * own is shown with nothing under it, which is the honest answer to a term only the heading contains.
 */
export const searchLogLines = (logs: string, term: string): LogSearchResult => {
  const sections = parseLogLines(logs);
  const needle = term.toLocaleLowerCase();
  const contains = (value: string): boolean =>
    value.toLocaleLowerCase().includes(needle);

  let matched = 0;
  const visible: LogSection[] = [];

  for (const section of sections) {
    const lines = section.lines.filter(contains);
    const headingMatches =
      section.unit !== null && contains(headingOf(section.unit));
    if (lines.length === 0 && !headingMatches) continue;

    matched += lines.length + (headingMatches ? 1 : 0);
    visible.push({ unit: section.unit, lines });
  }

  return { sections: visible, matched, total: countLines(sections) };
};

/** A term is a search once it says something. */
export const isSearching = (term: string): boolean => term.trim().length > 0;

const countLines = (sections: LogSection[]): number =>
  sections.reduce(
    (total, section) =>
      total + section.lines.length + (section.unit === null ? 0 : 1),
    0,
  );

/** The pieces of a line, the ones the term matches marked out. */
export const highlightLine = (
  line: string,
  term: string,
): (string | JSX.Element)[] => {
  const parts = line.split(new RegExp(`(${escapeForRegExp(term)})`, 'giu'));

  return parts.map((part, index) =>
    index % 2 === 1 ? (
      <mark key={index} className="rounded-sm bg-primary/25 text-foreground">
        {part}
      </mark>
    ) : (
      part
    ),
  );
};

const escapeForRegExp = (value: string): string =>
  value.replace(/[.*+?^${}()|[\]\\]/gu, '\\$&');
