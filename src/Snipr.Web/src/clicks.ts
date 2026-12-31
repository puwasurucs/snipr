import type { LinkStats } from './api';

export type Day = { date: Date; clicks: number };

const DAY_MS = 24 * 60 * 60 * 1000;

/** The code in whatever was typed or pasted: "launch", "sho.rt/launch" or a full link. */
export function codeFrom(input: string) {
  return (
    input
      .trim()
      .replace(/[?#].*$/, '')
      .replace(/\/+$/, '')
      .split('/')
      .at(-1) ?? ''
  );
}

/** The API leaves out days without clicks. A chart that did the same would hide the quiet days. */
export function everyDay({ from, days }: LinkStats, now: Date): Day[] {
  const clicks = new Map(days.map((day) => [day.day, day.clicks]));
  const first = Date.parse(from);
  // The server's clock can already be on the next day.
  const last = Math.max(now.getTime(), first, ...days.map((day) => Date.parse(day.day)));

  return Array.from({ length: Math.floor((last - first) / DAY_MS) + 1 }, (_, index) => {
    const date = new Date(first + index * DAY_MS);
    return { date, clicks: clicks.get(date.toISOString().slice(0, 10)) ?? 0 };
  });
}
