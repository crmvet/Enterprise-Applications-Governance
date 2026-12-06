// S-25 Health: what needs fixing? (src/docs/demo/scenarios/S-25-health.md). Wave 8, W8-05 (docs/plan/wave-8-reporting.md,
// section 13): the board, a red cell and its side panel, and one fix that ends "waiting for approval". It plays after
// S-23 on the same store, so the verdict's numbers are those of the store as it stands: the checks read them from
// get_health and look for that sentence on the page, and name the rows, the cell and the item, which no earlier step
// changes (no other step reads Travel Requests' business owner). S-25.4 to S-25.6 (wave 8 review, round 2, R2-01 and
// R2-05) end on the fix: Mike names Sarah Mitchell successor to Greg Wilson, whose leave S-23.37 confirms, on Field
// Knowledge MCP Server; Jason Brooks, the deputy, and Sarah accept; the go-live approval Jason covered moves to Sarah
// (W8-06-1), and the board reads the item gone.
import { apiAll, apiData, decisionByStatement } from '../lib/api';
import { scenario, type Demo } from '../lib/demo';
import { waitingFor } from '../lib/story';

const ROW = 'People and workplace';
const CELL = `Red: Owners leaving, ${ROW}`;
const ITEM = 'Travel Requests: business owner Natalie Brooks is disabled in Entra';

// The Owners leaving cell of People and workplace: its button's name starts with its value, then "Red: Owners leaving,
// People and workplace" (the grid at 1280 px, the row's card at 390 px).
async function openCell(demo: Demo) {
  await demo.click({ text: CELL, contains: true, scope: 'main' });
  await demo.waitSheet();
  await demo.see(`${ROW}: owners leaving`, { scope: 'dialog', what: 'the side panel names the row and the signal' });
}

const escaped = (text: string) => text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

// Picks a person in the open sheet's person picker (a combobox), as S-22.21 picks its successor.
async function pickIn(demo: Demo, label: string, option: string) {
  const sheet = demo.page.getByRole('dialog').last();
  await sheet.getByRole('combobox', { name: new RegExp(`^${escaped(label)}( Required)?$`) }).first().click();
  await demo.page.getByRole('option', { name: new RegExp(`^${escaped(option)}`) }).first().click();
  await demo.settle();
}

// The Owners leaving cell of People and workplace and its Travel Requests item, as get_health counts them for Mike.
async function travelRequests(demo: Demo) {
  return demo.api('the Travel Requests item, through get_health', async () => {
    const board = await apiData<any>('mike', 'get_health', {});
    const row = (board?.rows ?? []).find((r: any) => r.name === ROW);
    const cell = (row?.cells ?? []).find((c: any) => c.signal === 'owners-leaving');
    const drill = await apiData<any>('mike', 'get_health', { row: row?.id, signal: 'owners-leaving' });
    const item = (drill?.items?.items ?? []).find((i: any) => i.label === ITEM);
    return { cell, item };
  });
}

// Greg Wilson's role on Field Knowledge MCP Server, and its go-live decision (the director proposes it; S-23.37 moves
// its business owner request to Jason Brooks).
const SHARED = 'Shared platforms';
const FKMS = 'Field Knowledge MCP Server';
const GREG_ITEM = /^Field Knowledge MCP Server: business owner Greg Wilson left on /;
const FKMS_GO_LIVE = 'Go live with the read-only tools for the field service desk.';

// The Owners leaving cell of Shared platforms and Greg Wilson's Field Knowledge MCP Server item, as get_health counts them.
async function sharedLeaving(demo: Demo) {
  return demo.api('the Shared platforms Owners leaving cell, through get_health', async () => {
    const board = await apiData<any>('mike', 'get_health', {});
    const row = (board?.rows ?? []).find((r: any) => r.name === SHARED);
    const cell = (row?.cells ?? []).find((c: any) => c.signal === 'owners-leaving');
    const drill = await apiData<any>('mike', 'get_health', { row: row?.id, signal: 'owners-leaving' });
    const items: any[] = drill?.items?.items ?? [];
    const item = items.find((i: any) => GREG_ITEM.test(String(i.label)));
    const reddest = (board?.reddest ?? []).some((i: any) => GREG_ITEM.test(String(i.label)));
    return { cell, item, items, reddest };
  });
}

// The cell's button: its value, then "<Status>: Owners leaving, Shared platforms".
const sharedCell = (status: string) => `${status.charAt(0).toUpperCase()}${status.slice(1)}: Owners leaving, ${SHARED}`;

// The owner change that names Sarah Mitchell business owner of Field Knowledge MCP Server, as a persona's approvals list it.
async function handOver(persona: 'jason' | 'sarah'): Promise<string | null> {
  return (await waitingFor(persona)).find(t => t.includes('Sarah Mitchell business owner') && t.includes(FKMS)) ?? null;
}

// The count S-25.4 read before the fix, for S-25.6 (the steps play in order in one worker).
let leavingBefore: number | null = null;

scenario('S-25', 'Health: what needs fixing?', step => {
  step('S-25.1 The verdict and the board', async ({ demo }) => {
    await demo.open('health', 'mike');
    await demo.see('Health');
    // The verdict as get_health words it for Mike on this store, on the page under the title.
    const board = await demo.api('the verdict, through get_health', () => apiData<any>('mike', 'get_health', {}));
    const sentence = String(board?.verdict?.sentence ?? '');
    demo.check(/^Estate (green|yellow|red)\. Portfolios: /.test(sentence), 'the verdict starts with the estate\'s status and counts the portfolios', sentence);
    if (sentence) await demo.see(sentence, { what: 'the verdict line' });
    await demo.see('Fix these first');
    await demo.see('The board');
    for (const name of ['Estate', 'Customer services', 'Field operations', 'Finance', 'Accounts payable', ROW, 'Shared platforms', 'Teams']) await demo.see(name, { scope: 'main', what: `the board names ${name}` });
    const row = (board?.rows ?? []).find((r: any) => r.name === ROW);
    demo.check(row?.status === 'red', `${ROW} reads red`, JSON.stringify(row?.status ?? null));
    const finance = (board?.rows ?? []).find((r: any) => r.name === 'Finance');
    const payable = (board?.rows ?? []).find((r: any) => r.name === 'Accounts payable');
    demo.check(payable?.parentPortfolioId && payable.parentPortfolioId === finance?.refId, 'Accounts payable sits under Finance', JSON.stringify({ parent: payable?.parentPortfolioId ?? null, finance: finance?.refId ?? null }));
    demo.check(await demo.has({ text: CELL, contains: true, scope: 'main' }), `the board shows ${ROW} red on Owners leaving`);
  });

  step('S-25.2 A red cell and its side panel', async ({ demo }) => {
    await demo.open('health', 'mike');
    await openCell(demo);
    await demo.see('Green at 0, from the health-thresholds setting. Red from 1, from the health-thresholds setting.', { scope: 'dialog', what: 'the threshold line names both bounds and their setting' });
    await demo.see('What needs fixing', { scope: 'dialog' });
    await demo.see(ITEM, { scope: 'dialog', what: 'the item names Travel Requests and Natalie Brooks' });
    const found = await travelRequests(demo);
    demo.check(found?.cell?.status === 'red', `the cell reads red through get_health`, JSON.stringify(found?.cell ?? null));
    if (!found?.item?.pending) demo.check(await demo.has({ text: `Name the successor: ${ITEM}`, scope: 'dialog' }), 'the item offers "Name the successor"');
    else demo.note('Travel Requests\' successor is already proposed on this store: the item reads "waiting for approval".');
    await demo.closeSheet();
  });

  step('S-25.3 Name the successor from the panel', async ({ demo }) => {
    await demo.open('health', 'mike');
    const before = await travelRequests(demo);
    if (before?.item?.pending) {
      demo.missing('Travel Requests\' successor is already proposed on this store (S-25.3 proposes it once)');
      return;
    }
    await openCell(demo);
    await demo.act('Mike names Karen Webb as the successor to Natalie Brooks from the panel and sends it for approval', async () => {
      demo.writes('propose_owner_change@pages/owners-reviews/OwnerSheets#ProposeOwnerChangeSheet', 'submit_record@pages/data/sheetParts#SubmitFollowUp');
      await demo.proposeAndSubmit({
        open: { text: `Name the successor: ${ITEM}`, scope: 'dialog' },
        fill: async () => {
          await demo.see('Propose a successor', { scope: 'dialog' });
          await demo.see('Natalie Brooks, Business owner', { scope: 'dialog', what: 'the sheet ends Natalie Brooks as business owner' });
          await pickIn(demo, 'Successor', 'Karen Webb');
          await demo.fill('Reason', 'Natalie left; Karen, the sponsor, takes the business owner role until a new owner is named.', 'dialog');
        },
        preview: 'Check first',
        submit: 'Propose',
        what: 'Name the successor',
        sendShows: [/Submitted\./],
      });
    });
    // A read-only run skips the write: the panel still offers the fix, and the state after the write is not this run's to
    // check (final round of wave 8: the checks below failed read only, on a store where nothing was proposed).
    if (demo.readOnly) {
      demo.check(await demo.has({ text: `Name the successor: ${ITEM}`, scope: 'dialog' }), 'the item offers "Name the successor" (read only: the write is skipped)');
      await demo.closeSheet();
      return;
    }
    // Back on the board: the cell stays red until the decision is accepted, and the item waits instead of offering the fix.
    await demo.open('health');
    demo.check(await demo.has({ text: CELL, contains: true, scope: 'main' }), `${ROW} still reads red on Owners leaving`);
    await openCell(demo);
    await demo.see(/proposed, waiting for approval/, { scope: 'dialog', what: 'the item reads "proposed, waiting for approval"' });
    demo.check(!(await demo.has({ text: `Name the successor: ${ITEM}`, scope: 'dialog' })), 'the item no longer offers "Name the successor"');
    const after = await travelRequests(demo);
    demo.check(/proposed, waiting for approval$/.test(String(after?.item?.pending?.words ?? '')), 'get_health marks the item pending', JSON.stringify(after?.item?.pending ?? null));
    demo.check(after?.cell?.status === 'red', 'the cell stays red until the decision is accepted', JSON.stringify(after?.cell?.status ?? null));
    await demo.closeSheet();
  });

  step('S-25.4 Name the successor to a confirmed leave', async ({ demo }) => {
    await demo.open('health', 'mike');
    const before = await sharedLeaving(demo);
    if (!before?.item) {
      demo.missing('Greg Wilson\'s confirmed leave has no Owners leaving item on Field Knowledge MCP Server (S-23.37 records and confirms it)');
      return;
    }
    leavingBefore = Number(before.cell?.count ?? before.cell?.value ?? before.items.length);
    const label = String(before.item.label);
    await demo.click({ text: sharedCell(String(before.cell?.status ?? 'red')), contains: true, scope: 'main' });
    await demo.waitSheet();
    await demo.see(`${SHARED}: owners leaving`, { scope: 'dialog', what: 'the side panel names the row and the signal' });
    await demo.see(label, { scope: 'dialog', what: 'the item names Field Knowledge MCP Server and Greg Wilson' });
    await demo.act('Mike names Sarah Mitchell as the successor to Greg Wilson from the panel and sends it for approval', async () => {
      demo.writes('propose_owner_change@pages/owners-reviews/OwnerSheets#ProposeOwnerChangeSheet', 'submit_record@pages/data/sheetParts#SubmitFollowUp');
      await demo.proposeAndSubmit({
        open: { text: `Name the successor: ${label}`, scope: 'dialog' },
        fill: async () => {
          await demo.see('Propose a successor', { scope: 'dialog' });
          await demo.see('Greg Wilson, Business owner', { scope: 'dialog', what: 'the sheet ends Greg Wilson as business owner' });
          await pickIn(demo, 'Successor', 'Sarah Mitchell');
          await demo.fill('Reason', 'Greg left today; Sarah Mitchell takes the business owner role of the field service desk tools.', 'dialog');
        },
        preview: 'Check first',
        submit: 'Propose',
        what: 'Name the successor',
        sendShows: ['Submitted. 2 approvals are asked.', /Sarah Mitchell.{0,60}asked by name about the business owner role/],
      });
    });
    const after = await sharedLeaving(demo);
    demo.check(!after?.item, 'a confirmed leave with a successor proposed leaves the Owners leaving list', JSON.stringify(after?.item ?? null));
  });

  step('S-25.5 The approvers accept on the decision page', async ({ demo }) => {
    await demo.as('jason');
    const statement = await handOver('jason');
    if (!statement) {
      demo.missing('no owner change of Field Knowledge MCP Server waits for Jason Brooks on this store (S-25.4)');
      await demo.open('approvals?view=mine');
      return;
    }
    const goLive = await decisionByStatement('mike', FKMS_GO_LIVE);
    const covered = (goLive?.approvals?.records ?? goLive?.records ?? []).find((r: any) => r.outcome?.meaning === 'pending' && r.askedOwnerRole?.key === 'business-owner');
    await demo.act('Jason, the deputy, approves the owner change for the owner who left', async () => {
      demo.writes('answer_approval@components/actions#AnswerSheet');
      await demo.openCard(statement);
      await demo.answer('Sarah takes the role I covered for Greg.', { answerShows: ['The decision stays proposed.'] });
    });
    await demo.as('sarah');
    const mine = await handOver('sarah');
    if (!mine) {
      demo.check(false, 'the owner change waits for Sarah Mitchell, asked by name', String(mine));
      return;
    }
    await demo.openCard(mine);
    await demo.see('You are asked by name.');
    await demo.act('Sarah accepts the business owner role; the go-live approval Jason covered moves to her', async () => {
      const answer = await demo.answer('Yes: I take the business owner role of the field service desk tools.', { answerShows: ['The decision is now accepted.', /open approvals? of the application moved to the new owner\. Nothing is approved by this: the new owner decides\./] });
      // N moved: the open approvals Jason covered on Field Knowledge MCP Server (1 on a fresh store after S-23).
      const moved = Number(/(\d+) open approvals? of the application moved/.exec(answer.text)?.[1] ?? 0);
      demo.check(moved >= 1, 'the answer says the approvals Jason covered moved to the new owner', answer.text);
      demo.note(`${moved} open approvals of Field Knowledge MCP Server moved to Sarah Mitchell.`);
    });
    await demo.api('Sarah Mitchell is business owner of Field Knowledge MCP Server', async () => {
      const app = (await apiAll<any>('mike', 'find_applications', { text: FKMS })).find((a: any) => a.name === FKMS);
      const owners = await apiData<any>('mike', 'get_application_owners', { businessApplicationId: app?.businessApplicationId });
      const main = (owners?.owners ?? []).filter((o: any) => (o.ownerRole?.key ?? o.ownerRoleKey) === 'business-owner' && !o.isDeputy).map((o: any) => o.principal?.displayLabel ?? o.holder?.displayLabel);
      demo.check(main.includes('Sarah Mitchell') && !main.includes('Greg Wilson'), 'get_application_owners: Sarah Mitchell is the business owner, Greg Wilson no longer', JSON.stringify(main));
      if (covered) demo.note(`Jason's covered request ${covered.approvalRecordId} was pending before Sarah answered.`);
    });
  });

  step('S-25.6 The board again, and the approval with its new owner', async ({ demo }) => {
    await demo.open('health', 'mike');
    const now = await sharedLeaving(demo);
    const count = Number(now?.cell?.count ?? now?.cell?.value ?? now?.items?.length ?? NaN);
    if (leavingBefore !== null) demo.check(count === leavingBefore - 1, `the Owners leaving cell of ${SHARED} counts one less than before S-25.4 (${leavingBefore})`, String(count));
    else demo.note('S-25.4 did not run in this worker: the count before the fix is not known here.');
    demo.check(!now?.item, `the Owners leaving panel of ${SHARED} no longer lists Field Knowledge MCP Server`, JSON.stringify(now?.item ?? null));
    demo.check(!now?.reddest, '"Fix these first" does not list Field Knowledge MCP Server', String(now?.reddest));
    // A green cell has no items to list, and on a phone the board folds its green cells into "N signals green" (final
    // round of wave 8: the read-only run at 390 px, where S-25.4 made no fix and the cell read green, found no control).
    if (now?.cell?.status && now.cell.status !== 'green') {
      await demo.click({ text: sharedCell(String(now.cell.status)), contains: true, scope: 'main' });
      await demo.waitSheet();
      await demo.notSee(GREG_ITEM, { scope: 'dialog', what: 'the panel lists no item for Field Knowledge MCP Server' });
      await demo.closeSheet();
    }
    await demo.open('approvals?view=mine', 'sarah');
    if (!(await waitingFor('sarah')).includes(FKMS_GO_LIVE)) {
      demo.missing('the go-live approval of Field Knowledge MCP Server does not wait for Sarah Mitchell (S-25.5)');
      return;
    }
    await demo.see(FKMS_GO_LIVE, { scope: 'main', what: 'Sarah\'s Waiting for me lists the go-live request' });
    const goLive = await decisionByStatement('sarah', FKMS_GO_LIVE);
    await demo.open(`records/decision/${String(goLive?.decision?.decisionId ?? goLive?.decisionId).toLowerCase()}`);
    await demo.see('the business owner role has a new holder, so the decision now asks Sarah Mitchell', { scope: 'main', what: 'Jason\'s request reads canceled: the role has a new holder' });
  });
});
