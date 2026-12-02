// S-13 PMO: measures and slide-back signals (src/docs/demo/scenarios/S-13-measures.md). Reads only; the values move
// with what was played before, so the checks name the measures and signals, not their numbers.
import { apiCall, apiData, day, mcpCall, ToolRefused } from '../lib/api';
import { scenario } from '../lib/demo';

// The two measures whose history the estate seeds (AI drafts a person took forward, answered approvals): each has a
// value in an earlier window than the newest, and its baseline sits in an older window than its newest value.
const WITH_HISTORY = ['decisions-on-time', 'ai-work-accepted'];

// Signal n's own block of the list: its words up to the next signal, then the state it reads.
const signal = (n: number, state: string) => new RegExp(`Signal ${n}:((?!Signal \\d+:).){0,900}${state}`);

// A day as the web app writes it: "2 Dec" (a window's column) and "2 Dec 2026" (the line on the windows).
const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
const dayMonth = (d: string) => `${Number(d.slice(8, 10))} ${MONTHS[Number(d.slice(5, 7)) - 1]}`;
const dayMonthYear = (d: string) => `${dayMonth(d)} ${d.slice(0, 4)}`;

// The UTC day of now, as YYYY-MM-DD. Never the run's own calendar day (day(0)), which west of UTC in the evening is a
// day behind it.
const utcDay = () => new Date().toISOString().slice(0, 10);

// get_measures as Mateo with a chosen day (null: no day), worked out from the UTC day at the call. Asked once more when
// the answer is on the UTC day and the UTC day turned during the call: the day sent may then be two days from the
// server's, which the server rightly does not take.
async function measuresOn(localDay: (utc: string) => string | null): Promise<{ data: any; summary: string; utc: string; sent: string | null }> {
  for (let attempt = 0; ; attempt++) {
    const utc = utcDay();
    const sent = localDay(utc);
    const r = await apiCall('mateo', 'get_measures', { windowDays: 30 }, { localDay: sent });
    if (!r.body?.ok) throw new ToolRefused('get_measures', r.status, r.body?.error);
    if (attempt === 0 && r.body.data?.dayBasis === 'utc' && utcDay() !== utc) continue;
    return { data: r.body.data, summary: String(r.body.summary ?? ''), utc, sent };
  }
}

const dayBefore = (d: string) => new Date(Date.parse(`${d}T00:00:00Z`) - 86400000).toISOString().slice(0, 10);

const newestEnd = (data: any) => {
  const windows: any[] = data?.windows ?? [];
  return windows.length ? windows.reduce((a, b) => (Number(b.index) > Number(a.index) ? b : a)).to : null;
};

scenario('S-13', 'PMO: measures and slide-back signals', step => {
  step('S-13.1 Nine measures, read in pairs', async ({ demo }) => {
    await demo.open('measures', 'mateo');
    await demo.see("9 of 9 measures have a target set in your configuration; 4 of 10 signal thresholds are set in your configuration, the rest are the playbook's defaults.");
    for (const figure of ['Signals firing', 'Measures improving', 'Measures slipping', 'Nothing to compare', 'Targets met']) await demo.see(figure, { what: `the figure "${figure}"` });
    await demo.see('Of 9 measures with a target');
    await demo.count('The measures', 9);
    await demo.see('Lead time from idea to production');
    await demo.see('Slide-back signals');
    // The trend behind the bars, as Mateo reads it: windows hold values before the newest, so the baseline is history,
    // not the newest window itself. It holds at any store age, since the history moves with the estate.
    await demo.api('the measure history, through get_measures', async () => {
      const data = await apiData<any>('mateo', 'get_measures', {});
      for (const key of WITH_HISTORY) {
        const m = (data?.measures ?? []).find((x: any) => x.key === key);
        const valued = (m?.trend ?? []).filter((p: any) => p.value !== null && p.value !== undefined).map((p: any) => Number(p.index));
        const newest = valued.length ? Math.max(...valued) : null;
        const shown = JSON.stringify({ trend: (m?.trend ?? []).map((p: any) => [p.index, p.value]), baseline: m?.baseline ?? null });
        demo.check(valued.length >= 2, `${m?.label ?? key}: at least two windows hold a value`, shown);
        demo.check(m?.baseline && newest !== null && Number(m.baseline.index) < newest, `${m?.label ?? key}: the baseline is in an older window than the newest value`, shown);
      }
    });
  });

  step('S-13.2 One measure, its target and its rows', async ({ demo }) => {
    await demo.open('measures', 'mateo');
    await demo.click({ text: 'Short of their target', prefix: true, scope: 'main' });
    await demo.see('Owner coverage');
    await demo.see(/Owner coverage.{0,200}Watched by the PMO/, { what: 'Owner coverage is watched by the PMO' });
    await demo.see(/Owner coverage.{0,300}G2/, { what: 'Owner coverage carries G2' });
    await demo.see('Short of its target');
    await demo.see('Target: 95%, set in your configuration');
    await demo.click({ text: 'Open the', prefix: true, near: 'Owner coverage', scope: 'main' });
    await demo.see(/Close the rows|Hide the rows|rows? behind/i, { what: 'the rows behind Owner coverage open' });
  });

  step('S-13.3 The slide-back signals', async ({ demo }) => {
    await demo.open('measures', 'mateo');
    await demo.count('Slide-back signals', 10);
    if (demo.seeded('Signal 6 fires on Claude Code\'s seeded work')) await demo.see(signal(6, 'Firing'), { what: 'Signal 6, AI work outside the sanctioned clients, is firing' });
    await demo.see(signal(8, 'Firing'), { what: 'Signal 8, an approval with no named human approver, is firing' });
    await demo.see(signal(2, 'Read outside the product'), { what: 'Signal 2 is read outside the product' });
    await demo.see(signal(7, 'Read outside the product'), { what: 'Signal 7 is read outside the product' });
    await demo.see('Record a decision');
  });

  step("S-13.4 The windows end on the reader's day", async ({ demo }) => {
    const before = day(0);
    await demo.open('measures', 'mateo');
    const line = await demo.see(/Six windows of 30 days, the newest ending today, (\d{1,2} [A-Z][a-z]{2} \d{4})\./, { what: 'the line on the windows says the newest ends today' });
    // The run's own calendar day is the browser's, the day the web app sends; a run that crosses midnight takes either.
    const today = [before, day(0)].find(d => line?.[1] === dayMonthYear(d)) ?? null;
    demo.check(today !== null, "the newest window ends on the run's own calendar day", `the line names ${line?.[1] ?? 'no day'}; the run's day is ${before}`);
    // The six columns, oldest to newest, as the server ends them on the same day; the last is labelled today.
    const ends = await demo.api('the windows the page reads, through get_measures', async () => {
      const data = await apiData<any>('mateo', 'get_measures', { windowDays: 30 });
      const sorted = [...(data?.windows ?? [])].sort((a: any, b: any) => Number(a.index) - Number(b.index)).map((w: any) => String(w.to));
      demo.check(data?.dayBasis === 'caller', "the web app's day counts: dayBasis caller", String(data?.dayBasis));
      demo.check(sorted.length === 6 && data?.asOf === sorted[5], "six windows, and asOf is the newest window's end", JSON.stringify({ asOf: data?.asOf, ends: sorted }));
      return sorted;
    });
    if (today && ends?.length === 6) {
      demo.check(ends[5] === today, "the server's newest window ends on the run's own day", `${ends[5]} and ${today}`);
      await demo.see(ends.map(dayMonth).join(' '), { what: `the columns read ${ends.map(dayMonth).join(', ')}, the last labelled ${dayMonth(today)}` });
    }

    // A US evening, from any machine at any hour: the reader's day is the day before the UTC day.
    await demo.api("a reader's day one before the UTC day, through get_measures", async () => {
      const { data, summary, utc, sent } = await measuresOn(dayBefore);
      const shown = JSON.stringify({ sent, utc, dayBasis: data?.dayBasis, asOf: data?.asOf, newest: newestEnd(data), summary });
      demo.check(data?.dayBasis === 'caller' && data?.asOf === sent && newestEnd(data) === sent, `the windows end on ${sent}, the reader's day, not the UTC day ${utc}`, shown);
      demo.check(summary.includes(`the newest ending ${sent}, your calendar day`), "the summary names the reader's calendar day", shown);
    });
    // No day at all: the UTC day, and the answer says so.
    await demo.api('no day, through get_measures', async () => {
      const { data, summary, utc } = await measuresOn(() => null);
      const shown = JSON.stringify({ utc, dayBasis: data?.dayBasis, asOf: data?.asOf, newest: newestEnd(data), summary });
      demo.check(data?.dayBasis === 'utc' && data?.asOf === utc && newestEnd(data) === utc, `with no day the windows end on the UTC day ${utc}, named utc`, shown);
      demo.check(summary.includes(`the newest ending ${utc}, a UTC day`), 'the summary names a UTC day', shown);
    });
    // Claude Code over MCP: the endpoint never reads the day, and the summary names a UTC day.
    await demo.mcpRead('get_measures for Priya Castell', async () => {
      const r = await mcpCall('get_measures', { windowDays: 30 });
      demo.check(r.ok && (r.data as any)?.dayBasis === 'utc' && String(r.summary).includes(', a UTC day;'), 'get_measures over MCP: dayBasis utc, and the summary says "a UTC day"', String(r.summary ?? JSON.stringify(r.error)));
    });
  });
});
