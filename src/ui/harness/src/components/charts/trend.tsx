// A line over the windows against its target band (wave 8, W8-02-3): owner coverage, documents current and share
// registered, on a 0 to 100 percent scale so two cards compare honestly. A window with no value breaks the line and says
// "no snapshot"; a point read from a daily snapshot is a hollow dot and the newest, read from the records now, a filled
// one, so the source never rests on color alone. Each point's tooltip names its window, value and source.
import { chart } from '../../theme';
import { linePath, scaleLinear, thinLabels } from './geometry';
import { useWidth } from './figure';

export interface TrendPoint {
  key: string;
  label: string;
  value: number | null;
  source: 'snapshot' | 'records' | null;
  tip: string;
}

export function TrendLine({ points, band, target, ariaLabel, compact }: {
  points: TrendPoint[];
  band: { low: number; high: number } | null;
  target: number | null;
  ariaLabel: string;
  compact?: boolean;
}) {
  const [ref, width] = useWidth<HTMLDivElement>();
  const height = compact ? 132 : 150;
  const left = 34;
  const right = 12;
  const top = 16;
  const bottom = 22;
  const plotW = Math.max(0, width - left - right);
  const y = scaleLinear(0, 100, height - bottom, top);
  const slot = points.length ? plotW / points.length : plotW;
  const px = (i: number) => left + slot * (i + 0.5);
  const d = linePath(points.map((p, i) => ({ x: px(i), y: p.value === null ? null : y(clamp(p.value)) })));
  const shown = new Set(thinLabels(points.length, plotW, 44));
  const lastWithValue = [...points].reverse().find(p => p.value !== null);
  return (
    <div ref={ref} className="w-full">
      {width > 0 && (
        <svg width={width} height={height} role="img" aria-label={ariaLabel} className="block">
          {band && (
            <rect x={left} y={y(clamp(band.high))} width={plotW} height={Math.max(0, y(clamp(band.low)) - y(clamp(band.high)))} fill={chart.tealTint} />
          )}
          {[0, 50, 100].map(t => (
            <g key={t}>
              <line x1={left} x2={left + plotW} y1={y(t)} y2={y(t)} stroke={t === 0 ? chart.axis : chart.grid} strokeDasharray={t === 0 ? undefined : '2 3'} />
              <text x={left - 6} y={y(t)} dominantBaseline="central" textAnchor="end" className="fill-current text-navy-3 text-[11px] tabular-nums">{`${t}%`}</text>
            </g>
          ))}
          {target !== null && (
            <g>
              <line x1={left} x2={left + plotW} y1={y(clamp(target))} y2={y(clamp(target))} stroke={chart.teal} strokeWidth={1.5} strokeDasharray="5 3" />
              <text x={left + 4} y={y(clamp(target)) - 4} className="fill-current text-navy-2 text-[11px]">{`Target ${target}%`}</text>
            </g>
          )}
          <path d={d} fill="none" stroke={chart.blue} strokeWidth={2.5} strokeLinejoin="round" strokeLinecap="round" />
          {points.map((p, i) => (
            <g key={p.key}>
              <title>{p.tip}</title>
              {/* A transparent column per window, so the tooltip shows anywhere over its window. */}
              <rect x={left + slot * i} y={top} width={slot} height={height - top - bottom} fill="transparent" />
              {p.value === null ? (
                <text x={px(i)} y={y(0) - 8} textAnchor="middle" className="fill-current text-navy-3 text-[10px]">
                  <tspan x={px(i)} dy="-10">no</tspan>
                  <tspan x={px(i)} dy="11">snapshot</tspan>
                </text>
              ) : (
                <circle cx={px(i)} cy={y(clamp(p.value))} r={4.5} fill={p.source === 'snapshot' ? '#ffffff' : chart.blue} stroke={chart.blue} strokeWidth={2} />
              )}
              {p === lastWithValue && p.value !== null && (
                <text x={px(i)} y={y(clamp(p.value)) - 10} textAnchor="middle" className="fill-current text-navy text-[12px] font-semibold tabular-nums">{`${p.value}%`}</text>
              )}
              {shown.has(i) && <text x={px(i)} y={height - 6} textAnchor="middle" className="fill-current text-navy-3 text-[11px] tabular-nums">{p.label}</text>}
            </g>
          ))}
        </svg>
      )}
    </div>
  );
}

function clamp(v: number): number {
  return Math.max(0, Math.min(100, v));
}
