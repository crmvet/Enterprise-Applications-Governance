// The dependency network as a ring (wave 8, W8-02-4): applications as dots on arcs grouped by portfolio, dependencies as
// curved lines, each line colored by the portfolio of the application depended on. Focus or hover on a portfolio (its
// button in the key, or its arc) lights its links; a dot opens the application's dependency map. A dot is a link only
// when the dots sit at least 24 px apart (SC 2.5.8); otherwise the table beside it holds every map link. The portfolio
// names sit outside the ring, so a line's color is never the only way to tell its portfolio.
import { useMemo, useState } from 'react';
import { cn } from '../../lib/utils';
import { chart } from '../../theme';
import { arcPath, boxesClear, chordPath, cycle, dotRadius, labelAt, ringLayout } from './geometry';
import { useWidth } from './figure';

export interface RingApp {
  id: string;
  name: string;
  portfolio: string;
  dependants: number;
  href: string | null;
  label: string;
}

export interface RingPortfolio {
  key: string;
  name: string;
}

export interface RingLink {
  from: string;
  to: string;
}

const MIN_TARGET = 24;

export function DependencyRing({ portfolios, apps, links, ariaLabel, keyLabel }: { portfolios: RingPortfolio[]; apps: RingApp[]; links: RingLink[]; ariaLabel: string; keyLabel: string }) {
  const [ref, width] = useWidth<HTMLDivElement>();
  const [lit, setLit] = useState<string | null>(null);
  const [pinned, setPinned] = useState<string | null>(null);
  const [hoverApp, setHoverApp] = useState<string | null>(null);
  const active = lit ?? pinned;
  const color = useMemo(() => {
    const m = new Map<string, string>();
    portfolios.forEach((p, i) => m.set(p.key, cycle(chart.portfolios, i)));
    return m;
  }, [portfolios]);
  const size = Math.min(width, 560);
  const height = Math.max(320, size);
  const cx = width / 2;
  const cy = height / 2;
  const r = Math.max(60, Math.min(width / 2 - 120, height / 2 - 44));
  const groups = portfolios.map(p => ({ key: p.key, items: apps.filter(a => a.portfolio === p.key).sort((a, b) => b.dependants - a.dependants || a.name.localeCompare(b.name)).map(a => a.id) }));
  const layout = ringLayout(groups, cx, cy, r);
  const at = new Map(layout.nodes.map(n => [n.id, n]));
  const byId = new Map(apps.map(a => [a.id, a]));
  // The 24 px target of a dot is checked as its box (SC 2.5.8), and two boxes on a diagonal overlap even when their
  // centers are 24 px apart along the ring: so dots are links only when every two neighbours' boxes stay clear (wave 8
  // review, round 2: on the demo store at 1280 px the step check found 20 dot boxes overlapping).
  const dotsAreLinks = layout.spacing >= MIN_TARGET && boxesClear(layout.nodes, MIN_TARGET);
  const touches = (l: RingLink) => {
    if (hoverApp) return l.from === hoverApp || l.to === hoverApp;
    if (!active) return true;
    return byId.get(l.from)?.portfolio === active || byId.get(l.to)?.portfolio === active;
  };
  const dimmed = !!(active || hoverApp);
  return (
    <div className="flex flex-col gap-3">
      <div ref={ref} className="w-full">
        {width > 0 && (
          <svg width={width} height={height} role="group" aria-label={ariaLabel} className="block overflow-visible">
            {layout.arcs.map(a => {
              const c = color.get(a.key) ?? chart.slate;
              const label = labelAt(cx, cy, r + 26, a.mid);
              const name = portfolios.find(p => p.key === a.key)?.name ?? '';
              return (
                <g key={a.key} onMouseEnter={() => setLit(a.key)} onMouseLeave={() => setLit(null)} opacity={active && active !== a.key ? 0.45 : 1}>
                  <path d={arcPath(cx, cy, r + 12, a.start, a.end)} fill="none" stroke={c} strokeWidth={6} strokeLinecap="round" />
                  <text x={label.x} y={label.y} textAnchor={label.anchor} dominantBaseline="central" className="fill-current text-navy text-[12px] font-semibold">{name}</text>
                </g>
              );
            })}
            <g fill="none">
              {links.map((l, i) => {
                const a = at.get(l.from);
                const b = at.get(l.to);
                if (!a || !b) return null;
                const on = touches(l);
                const c = color.get(byId.get(l.to)?.portfolio ?? '') ?? chart.slate;
                return <path key={`${l.from}-${l.to}-${i}`} d={chordPath(a, b, cx, cy)} stroke={c} strokeWidth={on && dimmed ? 2.5 : 1.75} opacity={on ? 0.9 : 0.12} />;
              })}
            </g>
            {layout.nodes.map(n => {
              const app = byId.get(n.id);
              if (!app) return null;
              const c = color.get(app.portfolio) ?? chart.slate;
              const rad = dotRadius(app.dependants);
              const dot = (
                <>
                  <title>{app.label}</title>
                  {dotsAreLinks && <circle className="focus-ring" cx={n.x} cy={n.y} r={MIN_TARGET / 2} fill="transparent" stroke="none" />}
                  <circle cx={n.x} cy={n.y} r={rad} fill={app.dependants > 0 ? c : '#ffffff'} stroke={c} strokeWidth={2} />
                </>
              );
              const events = { onMouseEnter: () => setHoverApp(n.id), onMouseLeave: () => setHoverApp(null), onFocus: () => setHoverApp(n.id), onBlur: () => setHoverApp(null) };
              return dotsAreLinks && app.href ? (
                <a key={n.id} href={app.href} aria-label={app.label} className="outline-none focus-visible:[&>.focus-ring]:stroke-ring focus-visible:[&>.focus-ring]:stroke-2" {...events}>{dot}</a>
              ) : (
                <g key={n.id} {...events}>{dot}</g>
              );
            })}
          </svg>
        )}
      </div>
      <ul className="m-0 flex list-none flex-wrap gap-1.5 p-0" aria-label={keyLabel}>
        {portfolios.map(p => {
          const n = apps.filter(a => a.portfolio === p.key).length;
          const on = pinned === p.key;
          return (
            <li key={p.key}>
              <button
                type="button"
                aria-pressed={on}
                onClick={() => setPinned(on ? null : p.key)}
                onMouseEnter={() => setLit(p.key)}
                onMouseLeave={() => setLit(null)}
                onFocus={() => setLit(p.key)}
                onBlur={() => setLit(null)}
                className={cn(
                  'inline-flex min-h-7 cursor-pointer items-center gap-1.5 rounded-md border bg-card px-2 text-xs text-navy hover:bg-background focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-ring',
                  on ? 'border-primary ring-1 ring-primary' : 'border-line',
                )}
              >
                <span className="inline-block size-2.5 rounded-full" style={{ backgroundColor: color.get(p.key) }} aria-hidden />
                {`${p.name} (${n})`}
              </button>
            </li>
          );
        })}
      </ul>
    </div>
  );
}
