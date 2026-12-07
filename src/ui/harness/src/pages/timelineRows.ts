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

// The chart's lanes grouped by stage (wave 9, W9-02). One group per stage key, in the configured order (rank, then
// key, so with no labels read the keys stand in, in key order), each group's lanes by label; the lanes with no stage
// next; the lanes with no target last. A group's key is its stage key, never its label: two stages may share a label,
// and before the labels answer every key reads as its words, so a key built from the label repeated and React drew a
// stage heading with no lane under it on a first load.
export interface TimelineLane {
  key: string;
  label: string;
  stageKey: string | null;
}

export interface LaneGroup<L extends TimelineLane> {
  key: string;
  label: string;
  lanes: L[];
}

export const NO_TARGET = 'none';
export const NO_STAGE = 'no-stage';

export function laneGroups<L extends TimelineLane>(lanes: readonly L[], stages: { rank(key: string | null | undefined): number; label(key: string | null | undefined): string }): LaneGroup<L>[] {
  const groups = new Map<string, LaneGroup<L> & { order: [number, number, string] }>();
  for (const lane of lanes) {
    const noTarget = lane.key === NO_TARGET;
    const key = noTarget ? NO_TARGET : lane.stageKey ?? NO_STAGE;
    let group = groups.get(key);
    if (!group) {
      const order: [number, number, string] = noTarget ? [2, 0, ''] : lane.stageKey ? [0, stages.rank(lane.stageKey), lane.stageKey] : [1, 0, ''];
      group = { key, label: noTarget ? 'No target yet' : lane.stageKey ? stages.label(lane.stageKey) : 'No stage', lanes: [], order };
      groups.set(key, group);
    }
    group.lanes.push(lane);
  }
  return [...groups.values()]
    .sort((a, b) => a.order[0] - b.order[0] || a.order[1] - b.order[1] || (a.order[2] < b.order[2] ? -1 : a.order[2] > b.order[2] ? 1 : 0))
    .map(({ key, label, lanes: list }) => ({ key, label, lanes: [...list].sort((a, b) => a.label.localeCompare(b.label) || (a.key < b.key ? -1 : a.key > b.key ? 1 : 0)) }));
}
