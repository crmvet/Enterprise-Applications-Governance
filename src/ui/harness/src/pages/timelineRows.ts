// The timeline chart's rows within one lane (pages/Timeline.tsx). A change window is a link at least 24 px wide and a
// deployment marker a 24 px circle, each placed by its time. Two close in time would overlap, so a pointer could reach
// only part of one (WCAG 2.2 SC 2.5.8). Each goes on the first row of its lane where it overlaps nothing; the lane
// grows a row when none is free.

export interface Span {
  left: number;
  right: number;
}

// The row of each span, in the order given. Spans come sorted by left; a span may start where the last one on its row
// ends.
export function packRows(spans: Span[]): number[] {
  const ends: number[] = [];
  return spans.map(span => {
    let row = ends.findIndex(end => end <= span.left);
    if (row < 0) {
      row = ends.length;
      ends.push(span.right);
    } else {
      ends[row] = span.right;
    }
    return row;
  });
}

// How many rows the spans take: at least one, so an empty lane keeps its height.
export function rowCount(rows: number[]): number {
  return rows.reduce((most, row) => Math.max(most, row + 1), 1);
}

// The extent in px of a change window drawn from start to end percent of a chart width px wide: its link is at least
// 24 px wide.
export function windowSpan(startPct: number, endPct: number, width: number): Span {
  const left = (startPct / 100) * width;
  return { left, right: left + Math.max(24, ((endPct - startPct) / 100) * width) };
}

// The extent in px of a deployment marker centred at percent of a chart width px wide: a 24 px circle.
export function markerSpan(atPct: number, width: number): Span {
  const centre = (atPct / 100) * width;
  return { left: centre - 12, right: centre + 12 };
}
