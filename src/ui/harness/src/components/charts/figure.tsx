// The frame every Reporting chart shares (wave 8, W8-02-3): a <figure> with its caption, the chart, a legend, and a
// "Show the numbers" disclosure that holds the same values as a table whose cells carry the links to the records.
// Nothing is reachable only through a chart: every link a chart draws is also in its table.
import { ChevronRight } from 'lucide-react';
import { useCallback, useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { cn } from '../../lib/utils';

// The width of an element in CSS px, kept current. Charts draw in real pixels, so a pointer target the chart makes is
// as large on screen as the chart says (24 px for SC 2.5.8). 0 until the element is measured.
export function useWidth<T extends Element>(): [(el: T | null) => void, number] {
  const [width, setWidth] = useState(0);
  const observer = useRef<ResizeObserver | null>(null);
  const ref = useCallback((el: T | null) => {
    observer.current?.disconnect();
    observer.current = null;
    if (!el) return;
    setWidth(Math.floor(el.getBoundingClientRect().width));
    if (typeof ResizeObserver === 'undefined') return;
    observer.current = new ResizeObserver(entries => {
      const w = entries[0]?.contentRect.width;
      if (typeof w === 'number') setWidth(Math.floor(w));
    });
    observer.current.observe(el);
  }, []);
  useEffect(() => () => observer.current?.disconnect(), []);
  return [ref, width];
}

// An ID safe inside url(#...) and SVG references: React's useId without its colons.
export function useSvgId(prefix: string): string {
  return `${prefix}-${useId().replace(/[^a-zA-Z0-9_-]/g, '')}`;
}

export interface LegendItem {
  key: string;
  label: string;
  color: string;
  // How the series differs beyond its color: a hatched bar, a dashed line, a hollow or a filled dot.
  mark?: 'bar' | 'hatch' | 'line' | 'dash' | 'hollow' | 'dot';
}

export function Legend({ items, label }: { items: LegendItem[]; label: string }) {
  if (!items.length) return null;
  return (
    <ul className="m-0 flex list-none flex-wrap gap-x-4 gap-y-1 p-0 text-xs text-navy-2" aria-label={label}>
      {items.map(i => (
        <li key={i.key} className="flex items-center gap-1.5">
          <Swatch color={i.color} mark={i.mark ?? 'bar'} />
          <span>{i.label}</span>
        </li>
      ))}
    </ul>
  );
}

function Swatch({ color, mark }: { color: string; mark: NonNullable<LegendItem['mark']> }) {
  const id = useSvgId('swatch');
  return (
    <svg width="16" height="12" viewBox="0 0 16 12" aria-hidden focusable="false" className="shrink-0">
      {mark === 'hatch' && (
        <defs>
          <pattern id={id} width="4" height="4" patternUnits="userSpaceOnUse" patternTransform="rotate(45)">
            <rect width="4" height="4" fill={color} />
            <rect width="1.5" height="4" fill="#ffffff" opacity="0.55" />
          </pattern>
        </defs>
      )}
      {(mark === 'bar' || mark === 'hatch') && <rect x="1" y="1" width="14" height="10" rx="2" fill={mark === 'hatch' ? `url(#${id})` : color} />}
      {mark === 'line' && <line x1="1" y1="6" x2="15" y2="6" stroke={color} strokeWidth="2.5" />}
      {mark === 'dash' && <line x1="1" y1="6" x2="15" y2="6" stroke={color} strokeWidth="2" strokeDasharray="3 2" />}
      {mark === 'hollow' && <circle cx="8" cy="6" r="4" fill="#ffffff" stroke={color} strokeWidth="2" />}
      {mark === 'dot' && <circle cx="8" cy="6" r="4.5" fill={color} />}
    </svg>
  );
}

// The chart's frame. caption is the visible sentence under the chart; numbers is the table behind "Show the numbers";
// open shows the table without the disclosure (the 390 px layout of a chart whose table replaces it).
export function ChartFigure(props: {
  title: string;
  caption: ReactNode;
  children?: ReactNode;
  numbers: ReactNode;
  legend?: ReactNode;
  footer?: ReactNode;
  tableOnly?: boolean;
  className?: string;
}) {
  const captionId = useSvgId('chart-caption');
  // The table is drawn only while the disclosure is open: a closed <details> still lays its content out, so the links
  // of a table (the network's map links) sat under the next panels and failed the target size check (SC 2.5.8; wave 8
  // review, round 2, found on S-24 at 1280 px).
  const [numbersOpen, setNumbersOpen] = useState(false);
  return (
    <figure className={cn('m-0 flex min-w-0 flex-col gap-2', props.className)} aria-labelledby={captionId}>
      {props.legend}
      {!props.tableOnly && props.children}
      {props.tableOnly && <div className="overflow-x-auto">{props.numbers}</div>}
      <figcaption id={captionId} className="text-xs leading-4 text-navy-3">{props.caption}</figcaption>
      {props.footer}
      {!props.tableOnly && (
        <details className="group text-sm" open={numbersOpen} onToggle={e => setNumbersOpen(e.currentTarget.open)}>
          <summary className="inline-flex min-h-6 cursor-pointer list-none items-center gap-1 rounded-sm text-xs font-medium text-primary hover:text-brand-dark focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring [&::-webkit-details-marker]:hidden">
            <ChevronRight className="size-3.5 transition-transform group-open:rotate-90" aria-hidden />
            Show the numbers<span className="sr-only">{`: ${props.title}`}</span>
          </summary>
          {numbersOpen && <div className="mt-2 overflow-x-auto">{props.numbers}</div>}
        </details>
      )}
    </figure>
  );
}

// The numbers of a chart as a table: a caption, column heads, and rows whose first cell heads the row.
export function NumbersTable({ caption, columns, rows }: { caption: string; columns: string[]; rows: { key: string; cells: ReactNode[] }[] }) {
  return (
    <table className="w-full border-collapse text-left text-xs text-navy tabular-nums">
      <caption className="sr-only">{caption}</caption>
      <thead>
        <tr className="border-b border-line-strong">
          {columns.map((c, i) => <th key={c} scope="col" className={cn('px-2 py-1.5 font-semibold text-navy-2', i > 0 && 'text-right')}>{c}</th>)}
        </tr>
      </thead>
      <tbody>
        {rows.map(r => (
          <tr key={r.key} className="border-b border-line last:border-b-0">
            {r.cells.map((cell, i) => i === 0
              ? <th key={i} scope="row" className="px-2 py-1 font-normal">{cell}</th>
              : <td key={i} className="px-2 py-1 text-right">{cell}</td>)}
          </tr>
        ))}
      </tbody>
    </table>
  );
}

// A number in a table cell that opens the records behind it: at least 24 by 24 px (SC 2.5.8), its name starting with
// the number it shows (SC 2.5.3).
export function CountLink({ href, count, name }: { href: string | null; count: number | string; name: string }) {
  if (!href) return <>{count}</>;
  return (
    <a
      href={href}
      aria-label={name}
      className="inline-flex min-h-6 min-w-6 items-center justify-end rounded-sm px-1 font-semibold text-primary underline-offset-4 hover:text-brand-dark hover:underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring"
    >
      {count}
    </a>
  );
}
