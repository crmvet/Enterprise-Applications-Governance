// S-24 Reporting: is governance working? (src/docs/demo/scenarios/S-24-reporting.md). Wave 8, W8-02
// (docs/plan/wave-8-reporting.md, section 7): the four tiles, a coverage line with its target, the approval flow, AI
// approvals 0, and one drill to the records behind a bucket. It only reads, after S-23 and before S-25 on the same store,
// so every number is the store's as it stands: the checks read it from get_reporting as Jason and find it on the page.
import { apiData } from '../lib/api';
import { scenario, type Demo } from '../lib/demo';

// get_reporting as Jason reads it, 30-day windows (6 of them), the estate.
async function reporting(demo: Demo, input: object = {}) {
  return demo.api('the figures, through get_reporting', () => apiData<any>('jason', 'get_reporting', input));
}

const newest = (points: any[] | undefined) => [...(points ?? [])].sort((a, b) => a.index - b.index).pop();
const pct = (v: number | null | undefined) => (v === null || v === undefined ? 'No value' : `${Math.round(v)}%`);

// The coverage sentence the page writes under a line (pages/reporting/logic.ts coverageSentence).
function coverageSentence(series: any, windows: number, days: number): string {
  const values = (series?.points ?? []).filter((p: any) => p.value !== null).sort((a: any, b: any) => a.index - b.index);
  const target = series?.target !== null && series?.target !== undefined ? ` Target ${series.target}%.` : ' No target set.';
  if (!values.length) return `${series?.label} over ${windows} windows of ${days} days: no value yet.${target}`;
  return `${series.label} over ${windows} windows of ${days} days: from ${pct(values[0].value)} to ${pct(values[values.length - 1].value)}.${target}`;
}

scenario('S-24', 'Reporting: is governance working?', step => {
  step('S-24.1 The four tiles', async ({ demo }) => {
    await demo.open('reporting', 'jason');
    await demo.see('Is governance working?');
    const r = await reporting(demo);
    const total = Number(r?.composition?.total ?? NaN);
    demo.check(Number.isInteger(total) && total > 0, 'get_reporting counts the registered applications', String(r?.composition?.total));
    await demo.see(new RegExp(`Registered applications\\s*${total.toLocaleString('en-GB')}\\b`), { scope: 'main', what: `the tile "Registered applications" reads ${total}` });
    const owner = (r?.coverage?.series ?? []).find((s: any) => s.key === 'owner-coverage');
    await demo.see(new RegExp(`Owner coverage now\\s*${pct(newest(owner?.points)?.value)}`), { scope: 'main', what: 'the tile "Owner coverage now" reads the newest owner coverage' });
    const flow = newest(r?.approvalFlow?.points);
    const onTime = flow && flow.answered > 0 ? `${Math.round((flow.answeredOnTime / flow.answered) * 100)}%` : 'No value';
    await demo.see(new RegExp(`Decisions on time\\s*${onTime}`), { scope: 'main', what: `the tile "Decisions on time" reads ${onTime}` });
    if (flow && flow.answered > 0) await demo.see(`${flow.answeredOnTime} of ${flow.answered} ${flow.answered === 1 ? 'request' : 'requests'} answered on time, newest window`, { scope: 'main' });
    demo.check(Number(r?.aiWork?.aiApprovalsTotal) === 0, 'get_reporting counts 0 AI approvals', String(r?.aiWork?.aiApprovalsTotal));
    await demo.see(/AI approvals\s*0\s*AI drafts, people decide/, { scope: 'main', what: 'the tile "AI approvals" reads 0, "AI drafts, people decide"' });
  });

  step('S-24.2 A coverage line and its target', async ({ demo }) => {
    await demo.open('reporting', 'jason');
    await demo.see('Coverage over time');
    const r = await reporting(demo);
    const windows = (r?.windows ?? []).length;
    demo.check(windows === 6 && r?.windowDays === 30, 'the page reads 6 windows of 30 days', JSON.stringify({ windows, days: r?.windowDays }));
    const owner = (r?.coverage?.series ?? []).find((s: any) => s.key === 'owner-coverage');
    demo.check(owner?.target === 95, 'owner coverage has the target 95 the configuration sets', JSON.stringify(owner?.target ?? null));
    await demo.see(coverageSentence(owner, windows, r?.windowDays), { scope: 'main', what: 'the owner coverage line names its first and newest value and its target' });
    await demo.see(/Owner coverage over 6 windows of 30 days: from \d+% to \d+%\. Target 95%\./, { scope: 'main', what: 'the sentence ends "Target 95%."' });
    for (const key of ['Daily snapshot', 'Records now', 'Target']) await demo.see(key, { scope: 'main', what: `the key names "${key}"` });
    const docs = (r?.coverage?.series ?? []).find((s: any) => s.key === 'documents-current');
    demo.check(docs?.target === 90, 'documents current has the target 90', JSON.stringify(docs?.target ?? null));
    await demo.see(/Documents current over 6 windows of 30 days: .{0,40}Target 90%\./, { scope: 'main', what: 'Documents current reads "Target 90%."' });
  });

  step('S-24.3 The approval flow', async ({ demo }) => {
    await demo.open('reporting', 'jason');
    await demo.see('Approval flow');
    const r = await reporting(demo);
    const n = newest(r?.approvalFlow?.points);
    demo.check(!!n, 'get_reporting holds the newest window of the approval flow', JSON.stringify(r?.approvalFlow ?? null));
    if (n) {
      const overdue = n.overdue === null ? 'no overdue count' : `${n.overdue} overdue at its end`;
      await demo.see(`Approval requests per window. Newest window: ${n.asked} asked, ${n.answered} answered, ${n.answeredOnTime} on time, ${overdue}.`, { scope: 'main', what: 'the approval flow sentence counts the newest window as get_reporting does' });
    }
    for (const key of ['Asked', 'Answered', 'Answered on time']) await demo.see(key, { scope: 'main', what: `the key names "${key}"` });
    await demo.see(/Overdue at the window.s end/, { scope: 'main', what: 'the key names the overdue requests' });
  });

  step('S-24.4 AI work, and no AI approval', async ({ demo }) => {
    await demo.open('reporting', 'jason');
    await demo.see('AI work');
    const r = await reporting(demo);
    const n = newest(r?.aiWork?.points);
    const approvals = (r?.aiWork?.points ?? []).reduce((k: number, p: any) => k + Number(p.aiApprovals ?? 0), 0);
    demo.check(approvals === 0, 'get_reporting counts 0 AI approvals in every window', String(approvals));
    if (n) await demo.see(`AI drafts against decisions by a person, per window. Newest window: ${n.aiDrafts} AI drafts, ${n.decidedByPerson} person decisions. AI approvals in every window: 0.`, { scope: 'main', what: 'the AI work sentence: AI drafts, person decisions and 0 AI approvals' });
    for (const key of ['AI drafts', 'Decisions by a person', 'AI approvals']) await demo.see(key, { scope: 'main', what: `the key names "${key}"` });
  });

  step('S-24.5 One figure, the records behind it', async ({ demo }) => {
    await demo.open('reporting', 'jason');
    await demo.see('Tier by stage');
    const r = await reporting(demo);
    const cell = [...(r?.composition?.cells ?? [])].sort((a: any, b: any) => b.count - a.count)[0];
    demo.check(!!cell && cell.count > 0, 'get_reporting names a tier and stage with applications', JSON.stringify(cell ?? null));
    if (!cell) return;
    const behind = await reporting(demo, { figure: 'composition', bucket: cell.bucket });
    const names: string[] = (behind?.rows?.items ?? []).map((i: any) => String(i.label));
    demo.check(Number(behind?.rows?.totalCount) === cell.count, `the drill lists the ${cell.count} applications behind the cell`, JSON.stringify({ total: behind?.rows?.totalCount, count: cell.count }));
    await demo.act(`Jason opens the ${cell.count} applications of ${cell.stage.label}, ${cell.tier.label}`, async () => {
      await demo.click({ text: `${cell.count} ${cell.count === 1 ? 'application' : 'applications'}: ${cell.stage.label}, ${cell.tier.label}`, scope: 'main' });
      await demo.at(/\/applications\?/, 'the cell opens the applications register, filtered');
      for (const name of names.slice(0, 3)) await demo.see(name, { scope: 'main', what: `the register lists ${name}, behind the cell` });
    });
  });
});
