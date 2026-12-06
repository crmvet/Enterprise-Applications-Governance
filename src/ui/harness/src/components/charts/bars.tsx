// Bar charts of the Reporting page (wave 8): stacked bars (applications by tier, stacked by stage), grouped bars per
// window (the approval flow, AI work) and link bars (flagged deployments by flag type). Drawn in SVG at the chart's real
// width, so a bar that is a link is one only where it is at least 24 by 24 px (SC 2.5.8), and its name starts with the
// words it shows (SC 2.5.3). Text in a chart is navy on the white card, never on a bar, so the contrast every check
// measures is the contrast a person sees.
import { chart } from '../../theme';
import { groupedBars, niceMax, scaleLinear, stack, thinLabels, ticks } from './geometry';
import { useSvgId, useWidth } from './figure';

const MIN_TARGET = 24;
const linkFocus = 'outline-none focus-visible:[&>.focus-ring]:stroke-ring focus-visible:[&>.focus-ring]:stroke-2';

// ---------- stacked bars ----------

export interface StackRow {
  key: string;
  label: string;
  // The row's own list (the label is a link to it), or null.
  href: string | null;
  hrefName: string;
  parts: { key: string; value: number; href: string | null; name: string; tip: string }[];
}

export function StackedBars({ rows, colors, ariaLabel }: { rows: StackRow[]; colors: Record<string, string>; ariaLabel: string }) {
  const [ref, width] = useWidth<HTMLDivElement>();
  const rowH = 28;
  const gap = 12;
  const labelW = 76;
  const totalW = 40;
  const height = rows.length * (rowH + gap) - gap + 2;
  const max = Math.max(1, ...rows.map(r => r.parts.reduce((n, p) => n + p.value, 0)));
  const barW = Math.max(0, width - labelW - totalW);
  const x = scaleLinear(0, max, 0, barW);
  return (
    <div ref={ref} className="w-full">
      {width > 0 && (
        <svg width={width} height={height} role="group" aria-label={ariaLabel} className="block overflow-visible">
          {rows.map((r, i) => {
            const y = i * (rowH + gap);
            const parts = stack(r.parts.map(p => ({ key: p.key, value: p.value })));
            const total = parts.length ? parts[parts.length - 1].end : 0;
            return (
              <g key={r.key} transform={`translate(0 ${y})`}>
                {r.href ? (
                  <a href={r.href} aria-label={r.hrefName} className={linkFocus}>
                    <rect className="focus-ring" x={0} y={0} width={labelW - 8} height={rowH} rx={4} fill="transparent" stroke="none" />
                    <text x={2} y={rowH / 2} dominantBaseline="central" className="fill-current text-primary text-[13px] font-medium underline">{r.label}</text>
                  </a>
                ) : (
                  <text x={2} y={rowH / 2} dominantBaseline="central" className="fill-current text-navy text-[13px] font-medium">{r.label}</text>
                )}
                <line x1={labelW} x2={labelW} y1={-2} y2={rowH + 2} stroke={chart.axis} />
                {parts.map((p, j) => {
                  const w = x(p.end) - x(p.start);
                  if (w <= 0) return null;
                  const part = r.parts[j];
                  const rect = <rect className="focus-ring" x={labelW + x(p.start)} y={2} width={w} height={rowH - 4} fill={colors[p.key] ?? chart.slate} stroke="#ffffff" strokeWidth={1.5} />;
                  // The tip sits on a group around the link, never inside it: an SVG title inside the link counts as its text,
                  // and axe-core's label in name rule then finds text the link's name leaves out (final round of wave 8).
                  return part.href && w >= MIN_TARGET ? (
                    <g key={p.key}>
                      <title>{part.tip}</title>
                      <a href={part.href} aria-label={part.name} className={linkFocus}>
                        {rect}
                      </a>
                    </g>
                  ) : (
                    <g key={p.key}><title>{part.tip}</title>{rect}</g>
                  );
                })}
                <text x={labelW + x(total) + 6} y={rowH / 2} dominantBaseline="central" className="fill-current text-navy text-[13px] font-semibold tabular-nums">{total}</text>
              </g>
            );
          })}
        </svg>
      )}
    </div>
  );
}

// ---------- grouped bars per window ----------

export interface BarSeries {
  key: string;
  label: string;
  color: string;
  // bar: a bar per slot; hatch: a hatched bar (overdue, a flag); line: a line across the slots (AI approvals).
  kind: 'bar' | 'hatch' | 'line';
}

export interface BarSlot {
  key: string;
  label: string;
  values: (number | null)[];
  tip: string;
}

export function GroupedBars({ series, slots, ariaLabel, lineNote, compact }: { series: BarSeries[]; slots: BarSlot[]; ariaLabel: string; lineNote?: string; compact?: boolean }) {
  const [ref, width] = useWidth<HTMLDivElement>();
  const hatch = useSvgId('hatch');
  const height = compact ? 150 : 180;
  const left = 30;
  const top = 18;
  const bottom = 22;
  const plotW = Math.max(0, width - left - (lineNote ? 4 : 0));
  const plotH = height - top - bottom;
  const bars = series.filter(s => s.kind !== 'line');
  const lines = series.filter(s => s.kind === 'line');
  const values = slots.flatMap(s => s.values).filter((v): v is number => v !== null);
  const top_ = niceMax(Math.max(1, ...values));
  const y = scaleLinear(0, top_, top + plotH, top);
  const g = groupedBars(slots.length, bars.length, plotW, { slotGap: compact ? 8 : 14, barGap: 2 });
  const shown = new Set(thinLabels(slots.length, plotW, 44));
  const last = slots.length - 1;
  return (
    <div ref={ref} className="w-full">
      {width > 0 && (
        <svg width={width} height={height} role="img" aria-label={ariaLabel} className="block">
          <defs>
            <pattern id={hatch} width="5" height="5" patternUnits="userSpaceOnUse" patternTransform="rotate(45)">
              <rect width="5" height="5" fill={chart.amber} />
              <rect width="2" height="5" fill="#ffffff" opacity="0.5" />
            </pattern>
          </defs>
          {ticks(top_, 4).map(t => (
            <g key={t}>
              <line x1={left} x2={left + plotW} y1={y(t)} y2={y(t)} stroke={t === 0 ? chart.axis : chart.grid} strokeDasharray={t === 0 ? undefined : '2 3'} />
              <text x={left - 6} y={y(t)} dominantBaseline="central" textAnchor="end" className="fill-current text-navy-3 text-[11px] tabular-nums">{t}</text>
            </g>
          ))}
          {slots.map((s, i) => (
            <g key={s.key}>
              <title>{s.tip}</title>
              {bars.map((b, j) => {
                const v = s.values[series.indexOf(b)];
                if (v === null || v === undefined) return null;
                const h = Math.max(v > 0 ? 2 : 0, y(0) - y(v));
                const bx = left + g.barX(i, j);
                return (
                  <g key={b.key}>
                    <rect x={bx} y={y(0) - h} width={g.barWidth} height={h} rx={2} fill={b.kind === 'hatch' ? `url(#${hatch})` : b.color} />
                    {i === last && g.barWidth >= 14 && <text x={bx + g.barWidth / 2} y={y(0) - h - 4} textAnchor="middle" className="fill-current text-navy text-[11px] font-semibold tabular-nums">{v}</text>}
                  </g>
                );
              })}
              {shown.has(i) && <text x={left + g.slotX(i) + g.slotWidth / 2} y={height - 6} textAnchor="middle" className="fill-current text-navy-3 text-[11px] tabular-nums">{s.label}</text>}
            </g>
          ))}
          {lines.map(l => {
            const k = series.indexOf(l);
            const pts = slots.map((s, i) => ({ x: left + g.slotX(i) + g.slotWidth / 2, v: s.values[k] }));
            return (
              <g key={l.key}>
                <polyline points={pts.filter(p => p.v !== null).map(p => `${p.x},${y(p.v as number)}`).join(' ')} fill="none" stroke={l.color} strokeWidth={2.5} strokeDasharray="6 3" />
                {pts.map((p, i) => (p.v === null ? null : <circle key={i} cx={p.x} cy={y(p.v)} r={3} fill={l.color} />))}
                {lineNote && <text x={left + 4} y={top - 6} textAnchor="start" className="fill-current text-navy text-[11px] font-semibold">{lineNote}</text>}
              </g>
            );
          })}
        </svg>
      )}
    </div>
  );
}

// ---------- link bars (one bar per row, each row a link) ----------

export interface LinkBar {
  key: string;
  label: string;
  value: number;
  href: string | null;
  name: string;
}

export function LinkBars({ items, ariaLabel, color, hatched }: { items: LinkBar[]; ariaLabel: string; color: string; hatched?: boolean }) {
  const [ref, width] = useWidth<HTMLDivElement>();
  const hatch = useSvgId('bars-hatch');
  const rowH = 30;
  const labelW = Math.min(190, Math.max(120, Math.round(width * 0.42)));
  const valueW = 34;
  const max = Math.max(1, ...items.map(i => i.value));
  const barW = Math.max(0, width - labelW - valueW - 8);
  const x = scaleLinear(0, max, 0, barW);
  const height = items.length * rowH;
  return (
    <div ref={ref} className="w-full">
      {width > 0 && (
        <svg width={width} height={height} role="group" aria-label={ariaLabel} className="block">
          {hatched && (
            <defs>
              <pattern id={hatch} width="5" height="5" patternUnits="userSpaceOnUse" patternTransform="rotate(45)">
                <rect width="5" height="5" fill={color} />
                <rect width="2" height="5" fill="#ffffff" opacity="0.5" />
              </pattern>
            </defs>
          )}
          {items.map((it, i) => {
            const y0 = i * rowH;
            const w = it.value > 0 ? Math.max(3, x(it.value)) : 0;
            const label = (
              <>
                <rect className="focus-ring" x={0} y={y0 + 1} width={width} height={rowH - 2} rx={4} fill="transparent" stroke="none" />
                <text x={4} y={y0 + rowH / 2} dominantBaseline="central" className={it.href ? 'fill-current text-primary text-[13px] font-medium' : 'fill-current text-navy text-[13px]'}>{it.label}</text>
              </>
            );
            // The bar and its value are drawn beside the link, never inside it: the link's text is its label alone, which
            // its name starts with, so axe-core's label in name rule finds no text the name leaves out (final round of
            // wave 8). The row's focus ring still spans the whole row, and the drawing lets clicks through to the link.
            const bar = (
              <g pointerEvents="none">
                <line x1={labelW} x2={labelW} y1={y0 + 4} y2={y0 + rowH - 4} stroke={chart.axis} />
                {w > 0 && <rect x={labelW} y={y0 + 8} width={w} height={rowH - 16} rx={2} fill={hatched ? `url(#${hatch})` : color} />}
                <text x={labelW + w + 6} y={y0 + rowH / 2} dominantBaseline="central" className="fill-current text-navy text-[13px] font-semibold tabular-nums">{it.value}</text>
              </g>
            );
            return (
              <g key={it.key}>
                {it.href ? <a href={it.href} aria-label={it.name} className={`${linkFocus} [&:hover>.focus-ring]:fill-[#f5f5f5]`}>{label}</a> : label}
                {bar}
              </g>
            );
          })}
        </svg>
      )}
    </div>
  );
}
