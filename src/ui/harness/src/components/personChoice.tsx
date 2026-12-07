// A list of people to pick one from, as the engine's dry run gives them (wave 9): the hand-off's candidates and the
// people a fix may be asked of. Each row is a native radio button whose label starts with the person's name, so the
// accessible name holds the visible words (WCAG 2.5.3). A person the engine would refuse is greyed and cannot be picked,
// with the engine's reason under the name; the engine checks the pick again on the write.
import { cn } from '../lib/utils';

export interface PersonChoiceRow {
  objectId: string;
  name: string;
  // What they are to the request or the item: "Business owner, deputy", "architect".
  relation: string;
  enabled: boolean;
  // Why they cannot be picked, in the engine's words; null when they can.
  whyNot: string | null;
}

export function PersonChoice({ legend, name, rows, value, onChange, hint, required }: {
  legend: string;
  name: string;
  rows: PersonChoiceRow[];
  value: string | null;
  onChange: (objectId: string) => void;
  hint?: string;
  required?: boolean;
}) {
  return (
    <fieldset className="m-0 flex min-w-0 flex-col gap-1.5 border-0 p-0">
      <legend className="mb-1.5 flex items-center gap-2 text-sm leading-none font-medium text-navy">
        {legend}
        {required && <span className="text-xs font-normal text-navy-3">Required</span>}
      </legend>
      {rows.map(r => (
        <label
          key={r.objectId}
          className={cn(
            'flex items-start gap-2 rounded-md border px-3 py-2 text-sm',
            r.enabled ? 'cursor-pointer text-navy' : 'cursor-not-allowed bg-muted text-navy-3',
            value === r.objectId ? 'border-primary bg-info-soft' : 'border-line',
          )}
        >
          <input
            type="radio"
            name={name}
            className="mt-0.5 size-4 shrink-0 accent-[var(--primary)]"
            checked={value === r.objectId}
            disabled={!r.enabled}
            onChange={() => onChange(r.objectId)}
          />
          <span className="flex min-w-0 flex-col gap-0.5">
            <span className="font-medium">{r.name}</span>
            <span className="text-xs leading-relaxed">{r.relation}</span>
            {!r.enabled && r.whyNot && <span className="text-xs leading-relaxed [overflow-wrap:anywhere]">{r.whyNot}</span>}
          </span>
        </label>
      ))}
      {hint && <p className="m-0 text-xs leading-relaxed text-navy-3">{hint}</p>}
    </fieldset>
  );
}
