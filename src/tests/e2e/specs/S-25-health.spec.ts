// S-25 Health: what needs fixing? (src/docs/demo/scenarios/S-25-health.md). Wave 8, W8-05 (docs/plan/wave-8-reporting.md,
// section 13): the board, a red cell and its side panel, and one fix that ends "waiting for approval". It plays after
// S-23 on the same store, so the verdict's numbers are those of the store as it stands: the checks read them from
// get_health and look for that sentence on the page, and name the rows, the cell and the item, which no earlier step
// changes (no other step reads Travel Requests' business owner). S-25.4 to S-25.6 (wave 8 review, round 2, R2-01 and
// R2-05) end on the fix: Mike names Sarah Mitchell successor to Greg Wilson, whose leave S-23.37 confirms, on Field
// Knowledge MCP Server; Jason Brooks, the deputy, and Sarah accept; the go-live approval Jason covered moves to Sarah
// (W8-06-1), and the board reads the item gone.
// Wave 9 (docs/plan/wave-9.md, section 12): S-25.7 and S-25.8 (W9-03) hand that go-live request from Sarah to Jason, the
// deputy, and show it first in his work; Claude Code is never served the hand-off. S-25.9 and S-25.10 (W9-04) ask a
// named person to fix an item: Jason, the PMO, asks Sarah Mitchell, the business owner, to take Customer services'
// overdue review, and she answers that she cannot yet. Only a person the item's fix serves can be asked (S9-04), so the
// access check goes to its business owner. On a store after S-23 that overdue review is the access check of Contractor Portal (the plan
// named Quote Builder's architecture review, which S-06 completes); the steps find it through get_health.
import { apiAll, apiData, decisionByStatement, mcpTools } from '../lib/api';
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

// ---- wave 9 ----

const HAND_OFF_REASON = 'On leave from 8 December';
const CUSTOMER = 'Customer services';
const ASK_NOTE = 'Can you take this review this week?';
const DECLINE_NOTE = "The vendor has not sent this quarter's contractor list yet; I will do the check when it comes.";

// The go-live request of Field Knowledge MCP Server as a persona's Waiting for me lists it: pending, to the business owner.
async function goLiveRequest(persona: 'sarah' | 'jason'): Promise<any | null> {
  const items = await apiAll<any>(persona, 'list_approvals', { view: 'mine' });
  return items.find(i => i.decision?.statement === FKMS_GO_LIVE && i.outcome?.meaning === 'pending' && i.askedOwnerRole?.key === 'business-owner') ?? null;
}

// The Overdue reviews cell of Customer services and its first item that may be asked of someone, as get_health reads them
// for Jason; with the item's ask and the cell's status.
async function customerReview(demo: Demo) {
  return demo.api('the Overdue reviews cell of Customer services, through get_health', async () => {
    const board = await apiData<any>('jason', 'get_health', {});
    const row = (board?.rows ?? []).find((r: any) => r.name === CUSTOMER);
    const cell = (row?.cells ?? []).find((c: any) => c.signal === 'reviews-overdue');
    const drill = await apiData<any>('jason', 'get_health', { row: row?.id, signal: 'reviews-overdue' });
    const items: any[] = drill?.items?.items ?? [];
    const item = items.find((i: any) => i.entity === 'review' && (i.asked || (i.fix?.actions ?? []).some((a: any) => a.key === 'ask-for-fix'))) ?? null;
    return { cell, item, rowId: row?.id ?? null };
  });
}

// The cell's button: its value, then "<Status>: Overdue reviews, Customer services".
const customerCell = (status: string) => `${status.charAt(0).toUpperCase()}${status.slice(1)}: Overdue reviews, ${CUSTOMER}`;

// The fix request on that item, as list_fix_requests reads it for the persona.
async function fixRequestOf(persona: 'jason' | 'sarah', fixRequestId: string): Promise<any | null> {
  const list = await apiData<any>(persona, 'list_fix_requests', { fixRequestId });
  return (list?.items ?? [])[0] ?? null;
}

// The fix request S-25.9 makes, for S-25.10 (the steps play in order in one worker).
let askedFix: { fixRequestId: string; label: string } | null = null;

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

  step('S-25.7 Hand the approval to the deputy', async ({ demo }) => {
    await demo.open('approvals?view=mine', 'sarah');
    const request = await demo.api('the go-live request in Sarah\'s Waiting for me', () => goLiveRequest('sarah'));
    if (!request || request.handoff) {
      demo.missing(request ? 'the go-live request of Field Knowledge MCP Server is handed off already on this store' : 'the go-live approval of Field Knowledge MCP Server does not wait for Sarah Mitchell (S-25.5)');
      return;
    }
    demo.check(request.reassignable === true, 'list_approvals marks the request reassignable for Sarah, who it asks', JSON.stringify({ reassignable: request.reassignable }));
    await demo.see(FKMS_GO_LIVE, { scope: 'main', what: 'Sarah\'s Waiting for me lists the go-live request' });
    await demo.act('Sarah hands the go-live request to Jason Brooks, the deputy business owner', async () => {
      demo.writes('reassign_approval_request@pages/work-approvals/ReassignSheet#ReassignSheet');
      await demo.sheet({
        open: { text: 'Hand to someone else', near: FKMS_GO_LIVE, scope: 'main' },
        fill: async () => {
          await demo.see('Hand it to', { scope: 'dialog', what: 'the sheet lists who it may be handed to' });
          await demo.see(/Jason Brooks.{0,10}Deputy/, { scope: 'dialog', what: 'Jason Brooks is listed as the deputy' });
          await demo.choose('Jason Brooks', 'dialog');
          await demo.see('Shown to the person you hand it to, and kept on the request.', { scope: 'dialog', what: 'the sheet warns the reason is shown and kept' });
          await demo.fill('Reason', HAND_OFF_REASON, 'dialog');
        },
        preview: 'Check',
        submit: 'Hand it off',
        confirm: 'Hand it off',
        what: 'Hand to someone else',
        answerShows: [/handed to Jason Brooks\. It still expires in .+; anyone who holds the role may still answer\./],
      });
    });
    if (demo.readOnly) return;
    const goLive = await decisionByStatement('sarah', FKMS_GO_LIVE);
    const records: any[] = goLive?.approvals?.records ?? [];
    const handed = records.find(r => r.outcome?.meaning === 'pending' && r.handoff);
    demo.check(handed?.handoff?.handedTo?.displayLabel === 'Jason Brooks' && handed?.handoff?.handedBy?.displayLabel === 'Sarah Mitchell', 'get_decision: the open request is handed to Jason Brooks by Sarah Mitchell', JSON.stringify(handed?.handoff ?? null));
    const old = records.find(r => r.approvalRecordId === request.approvalRecordId);
    demo.check(old?.outcome?.meaning === 'cancelled' && handed?.expiresOn === request.expiresOn, 'the old request is canceled, and the new one keeps its expiry', JSON.stringify({ old: old?.outcome?.meaning ?? null, before: request.expiresOn, after: handed?.expiresOn ?? null }));
    await demo.open(`records/decision/${String(goLive?.decision?.decisionId ?? '').toLowerCase()}`);
    await demo.see(/Handed to Jason Brooks by Sarah Mitchell on \d{1,2} [A-Z][a-z]{2}/, { scope: 'main', what: 'the request line "Handed to Jason Brooks by Sarah Mitchell on <day>"' });
  });

  step('S-25.8 The deputy sees it handed to him', async ({ demo }) => {
    await demo.open('work', 'jason');
    const request = await demo.api('the go-live request in Jason\'s Waiting for me', () => goLiveRequest('jason'));
    if (!request?.handoff) {
      demo.missing('the go-live request of Field Knowledge MCP Server is not handed to Jason Brooks on this store (S-25.7)');
      return;
    }
    await demo.see(`Handed to you by Sarah Mitchell: ${HAND_OFF_REASON}.`, { scope: 'main', what: 'My work says who handed it and why' });
    await demo.see(FKMS_GO_LIVE, { scope: 'main', what: 'on the go-live request' });
    demo.check(request.reassignable !== undefined, 'list_approvals says whether Jason may hand it on', JSON.stringify({ reassignable: request.reassignable }));
    await demo.mcpRead('Claude Code is never served the hand-off', async () => {
      const tools = await mcpTools('jason');
      demo.check(tools.length > 0 && tools.includes('get_my_queue') && !tools.includes('reassign_approval_request'), 'tools/list on the MCP endpoint, as Jason through Claude Code: no reassign_approval_request', `${tools.length} tools`);
    });
  });

  step('S-25.9 Ask a named person to fix an item', async ({ demo }) => {
    await demo.open('health', 'jason');
    const before = await customerReview(demo);
    if (!before?.item || before.item.asked?.state === 'open') {
      demo.missing(before?.item ? 'Customer services\' overdue review is asked of someone already on this store' : 'Customer services has no overdue review to ask a fix for on this store');
      return;
    }
    const label = String(before.item.label);
    const status = String(before.cell?.status ?? 'yellow');
    await demo.click({ text: customerCell(status), contains: true, scope: 'main' });
    await demo.waitSheet();
    await demo.see(`${CUSTOMER}: overdue reviews`, { scope: 'dialog', what: 'the side panel names the row and the signal' });
    await demo.see(label, { scope: 'dialog', what: `the item ${label}` });
    const asked = await demo.act('Jason, the PMO, asks Sarah Mitchell, the business owner, to take the overdue review', async () => {
      demo.writes('ask_for_fix@pages/health/FixRequestSheets#AskFixSheet');
      return demo.sheet({
        open: { text: 'Ask someone to fix', near: label, scope: 'dialog' },
        fill: async () => {
          await demo.see('Ask someone to fix', { scope: 'dialog' });
          await demo.choose('Sarah Mitchell', 'dialog');
          await demo.fill('Note', ASK_NOTE, 'dialog');
        },
        preview: 'Check',
        submit: 'Ask',
        confirm: 'Ask',
        what: 'Ask someone to fix',
        answerShows: [/FIX-\d{4}: Sarah Mitchell is asked to fix /],
      });
    });
    if (demo.readOnly || !asked) {
      demo.check(await demo.has({ text: 'Ask someone to fix', near: label, scope: 'dialog' }), 'the item offers "Ask someone to fix" (read only: the write is skipped)');
      await demo.closeSheet();
      return;
    }
    const after = await customerReview(demo);
    const ask = after?.item?.asked;
    demo.check(ask?.state === 'open' && ask?.askedPerson?.displayLabel === 'Sarah Mitchell' && ask?.askedBy?.displayLabel === 'Jason Brooks', 'get_health: the item is asked of Sarah Mitchell by Jason Brooks', JSON.stringify(ask ?? null));
    demo.check(after?.cell?.status === before.cell?.status, `${CUSTOMER} still reads ${status} on Overdue reviews: the ask changes nothing on the item`, String(after?.cell?.status));
    if (ask?.fixRequestId) askedFix = { fixRequestId: ask.fixRequestId, label };
    await demo.open('health');
    demo.check(await demo.has({ text: customerCell(status), contains: true, scope: 'main' }), `the board still shows ${CUSTOMER} ${status} on Overdue reviews`);
    await demo.click({ text: customerCell(status), contains: true, scope: 'main' });
    await demo.waitSheet();
    await demo.see(/Asked of Sarah Mitchell by Jason Brooks on \d{1,2} [A-Z][a-z]{2}/, { scope: 'dialog', what: 'the item line "Asked of Sarah Mitchell by Jason Brooks on <day>"' });
    demo.check(await demo.has({ text: 'Withdraw', near: label, scope: 'dialog' }), 'Jason, who asked, may withdraw it');
    await demo.closeSheet();
  });

  step('S-25.10 The asked person answers', async ({ demo }) => {
    await demo.open('work', 'sarah');
    const found = askedFix ?? await demo.api('the open ask of Sarah Mitchell', async () => {
      const list = await apiData<any>('sarah', 'list_fix_requests', { askedOfMe: true, state: 'open' });
      const r = (list?.items ?? [])[0];
      return r ? { fixRequestId: r.fixRequestId, label: String(r.itemLabel ?? '') } : null;
    });
    const open = found ? await demo.api('the fix request, through list_fix_requests', () => fixRequestOf('sarah', found.fixRequestId)) : null;
    if (!found || open?.state !== 'open') {
      demo.missing('no open fix request asks Sarah Mitchell on this store (S-25.9)');
      return;
    }
    await demo.see('Asked to fix', { scope: 'main' });
    await demo.see(/Jason Brooks asks you to fix: /, { scope: 'main', what: 'the ask in Sarah\'s My work' });
    await demo.see(ASK_NOTE, { scope: 'main', what: 'with Jason\'s note' });
    await demo.act('Sarah answers that she cannot fix it yet, and says when she can', async () => {
      demo.writes('answer_fix_request@pages/health/FixRequestSheets#AnswerFixSheet');
      await demo.sheet({
        open: { text: "Can't fix this", near: 'Jason Brooks asks you to fix', scope: 'main' },
        fill: () => demo.fill('Note', DECLINE_NOTE, 'dialog'),
        submit: 'Send',
        what: "Can't fix this",
        answerShows: [/is closed: you can't fix it\. Jason Brooks reads your note on the board\./],
      });
    });
    if (demo.readOnly) return;
    const closed = await demo.api('the fix request after the answer', () => fixRequestOf('sarah', found.fixRequestId));
    demo.check(closed?.state === 'closed' && closed?.closeReason === 'declined' && closed?.closeNote === DECLINE_NOTE, 'list_fix_requests: the ask is closed as declined, with Sarah\'s note', JSON.stringify({ state: closed?.state, reason: closed?.closeReason }));
    await demo.see('The ask is closed.', { scope: 'main', what: 'the row says the ask is closed' });
    // As Jason: the board shows her answer, and offers the ask again.
    await demo.open('health', 'jason');
    const board = await customerReview(demo);
    demo.check(board?.item?.asked?.state === 'declined', 'get_health: the item shows the declined ask', JSON.stringify(board?.item?.asked ?? null));
    await demo.click({ text: customerCell(String(board?.cell?.status ?? 'yellow')), contains: true, scope: 'main' });
    await demo.waitSheet();
    await demo.see(`Sarah Mitchell declined: ${DECLINE_NOTE}`, { scope: 'dialog', what: 'the item line "Sarah Mitchell declined: <note>"' });
    demo.check(await demo.has({ text: 'Ask someone to fix', near: found.label, scope: 'dialog' }), '"Ask someone to fix" is offered again');
    await demo.closeSheet();
  });
});
