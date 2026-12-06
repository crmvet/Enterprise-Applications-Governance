// The tier by stage heat grid (wave 8, W8-02-3). It is drawn as an HTML table, not SVG: the grid is itself the table of
// its numbers, so a screen reader reads rows and columns as they are, and every check measures the text on the very
// fill it sits on. Stages run down (their names are long), tiers across. A cell with applications is a link to them,
// at least 24 by 24 px (SC 2.5.8), its name starting with the count it shows (SC 2.5.3). The fill darkens with the
// count; the count is always printed, so the color is never the only cue.
import { chart } from '../../theme';
import { heatFill, textOn } from './geometry';

export interface HeatCell {
  count: number;
  href: string | null;
  name: string;
}

export function HeatGrid({ caption, rows, columns, cell, corner }: {
  caption: string;
  rows: { key: string; label: string }[];
  columns: { key: string; label: string }[];
  cell: (row: string, column: string) => HeatCell;
  corner: string;
}) {
  const max = Math.max(0, ...rows.flatMap(r => columns.map(c => cell(r.key, c.key).count)));
  return (
    <table className="w-full table-fixed border-separate border-spacing-[3px] text-xs text-navy tabular-nums">
      <caption className="sr-only">{caption}</caption>
      <colgroup>
        <col className="w-[44%] narrow:w-[46%]" />
        {columns.map(c => <col key={c.key} />)}
      </colgroup>
      <thead>
        <tr>
          <th scope="col" className="px-1 py-1 text-left font-semibold text-navy-3">{corner}</th>
          {columns.map(c => <th key={c.key} scope="col" className="px-1 py-1 text-center font-semibold text-navy-2">{c.label}</th>)}
        </tr>
      </thead>
      <tbody>
        {rows.map(r => (
          <tr key={r.key}>
            <th scope="row" className="px-1 py-0.5 text-left leading-4 font-normal [overflow-wrap:break-word] text-navy">{r.label}</th>
            {columns.map(c => {
              const v = cell(r.key, c.key);
              const fill = heatFill(v.count, max, chart.heat);
              const color = fill ? textOn(fill, chart.navy) : undefined;
              return (
                <td key={c.key} className="h-7 rounded-[4px] p-0 text-center" style={{ backgroundColor: fill ?? '#f5f5f5', color: color ?? chart.slate }}>
                  {v.count > 0 && v.href ? (
                    <a
                      href={v.href}
                      aria-label={v.name}
                      className="flex h-7 min-w-6 items-center justify-center rounded-[4px] font-semibold underline-offset-2 hover:underline focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-ring"
                      style={{ color }}
                    >
                      {v.count}
                    </a>
                  ) : (
                    <span className="flex h-7 items-center justify-center">{v.count}</span>
                  )}
                </td>
              );
            })}
          </tr>
        ))}
      </tbody>
    </table>
  );
}
