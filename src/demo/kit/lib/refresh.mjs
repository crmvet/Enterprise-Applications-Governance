// refresh.mjs: "demo refresh --base <url>". Before a demo, no story approval request may have expired or be about to.
//   1. get_demo_freshness lists the story's requests that expired, or expire within --within-hours (default 48).
//   2. renew_approval_request ("Ask again", tool 100) asks each one again, as the platform admin persona mike (--as
//      names another; the proposer of a decision may also ask again). The engine closes the old request and opens the
//      new one with the expiry its rule gives. A request asked again already is left as it is.
//   3. The demo director runs again. It checks before it creates, so it adds only what is missing.
//   4. get_demo_freshness again: the demo is fresh, or the kit names what is left.
//   5. The store's age (the "Estate day" check of demo check): asking again cannot move the 180-day configuration
//      review, which falls 5 days after the estate day (wave 8, W8-03-1), so on an older store the kit says it is late
//      and names the rebuild. A warning only: the exit code stays the requests' own.
// --dry-run sends each "Ask again" with validateOnly and skips the director, so nothing is written.
// On a local run (dev mode), the work folder's state.json (--folder, as "local up" took it; default the kit's own) is
// read first: a store made days ago on purpose (local up --made-days-ago), or one whose make did not finish, served on
// the same port, is refused, because a refresh asks again and reruns the director on the real clock (wave 7).
import { UsageError } from './args.mjs';
import { Refused, connection, createClient, isLoopback, plain } from './client.mjs';
import { estateDayCheck } from './check.mjs';
import { folderNameOf, localStateOf, madeStoreRefusal, runDirector } from './local.mjs';
import { count } from './print.mjs';

// A role's label inside a sentence: "the business owner", but "the AI lead" and "the PMO".
const inSentence = label => (/^[A-Z]{2}/.test(label) ? label : label.charAt(0).toLowerCase() + label.slice(1));

function asked(request) {
  if (!request) return 'nobody';
  const person = request.askedPerson?.displayLabel;
  const role = request.askedOwnerRole?.label ?? request.askedRole?.label;
  return (person ? person + ' by name' : role ? 'the ' + inSentence(String(role)) : 'the same role') + (request.isConsultation ? ' (consulted)' : '');
}

function describe(item) {
  const d = item.decision ?? {};
  return (d.recordNumber ? d.recordNumber + ' ' : '') + '"' + plain(d.statement, 90) + '"' + (item.application?.name ? ' on ' + item.application.name : '');
}

export async function freshness(client, persona, withinHours) {
  try {
    return (await client.call(persona, 'get_demo_freshness', { withinHours })).data;
  } catch (e) {
    if (e instanceof Refused && e.code === 'not_found') {
      throw new UsageError('The server answers get_demo_freshness with not_found: it is not a demo install. Run the server with --Product:WebApp:Demo=true (a local run in Development) or in the Demo environment.');
    }
    throw e;
  }
}

// True when a local run's state.json names the server at base: a loopback URL on the same port.
export function stateServes(state, base) {
  try {
    const at = new URL(state?.base);
    return isLoopback(at) && isLoopback(base) && at.port === base.port;
  } catch {
    return false;
  }
}

// localState: reads the work folder's state.json; the kit's tests replace it.
export async function refresh(args, out, { env = process.env, fetchImpl, localState = localStateOf, now = new Date() } = {}) {
  const c = connection(args, { env });
  if (c.mode === 'dev' && !args.flag('--dry-run')) {
    const state = localState(args);
    const refusal = stateServes(state, c.base) ? madeStoreRefusal(state, 'refresh', folderNameOf(args)) : null;
    if (refusal) throw new UsageError(refusal);
  }
  const client = createClient({ ...c, ...(fetchImpl ? { fetchImpl } : {}) });
  const persona = args.text('--as', 'mike');
  // "Ask again" takes a request in its last 48 hours only (document 25, B25-24), so the kit looks no further ahead.
  const withinHours = args.number('--within-hours', 48, { min: 1, max: 48 });
  const dryRun = args.flag('--dry-run');
  const json = args.flag('--json');
  const log = line => { if (!json) out.log(line); };

  log('Demo refresh: ' + (c.mode === 'dev' ? 'local server, development identity' : 'demo install, persona switch') + ', as ' + persona + (dryRun ? ', dry run' : '') + '.');
  const before = await freshness(client, persona, withinHours);
  log('Before: ' + count(before.counts.expired, 'story request has expired', 'story requests have expired') + ', ' + count(before.counts.expiresSoon, 'expires', 'expire') + ' within ' + withinHours + ' hours.');

  const renewed = [];
  for (const item of before.items) {
    const line = { request: item.approvalRecordId, decision: item.decision?.recordNumber ?? null, statement: item.decision?.statement ?? '', application: item.application?.name ?? null, state: item.state, asked: asked(item.request) };
    try {
      const env2 = await client.call(persona, 'renew_approval_request', {
        approvalRecordId: item.approvalRecordId,
        ...(dryRun ? { validateOnly: true } : { clientRequestId: 'demo-refresh:' + item.approvalRecordId }),
      });
      const data = env2.data ?? {};
      const until = data.request?.expiresOn ? String(data.request.expiresOn).slice(0, 10) : null;
      line.outcome = dryRun ? 'would ask again' : data.renewed ? 'asked again' : 'already asked again';
      line.until = until;
      line.asksNow = data.request ? asked(data.request) : line.asked;
      log('  ' + line.outcome.padEnd(20) + describe(item) + ': asks ' + line.asksNow + (until ? ' until ' + until : '') + ' (was ' + (item.state === 'expired' ? 'expired' : item.hoursLeft + ' hours left') + ')');
    } catch (e) {
      line.outcome = 'not asked again';
      line.note = e instanceof Refused ? e.message : plain(e.message);
      log('  ' + line.outcome.padEnd(20) + describe(item) + ': ' + plain(line.note, 240));
    }
    renewed.push(line);
  }
  if (!before.items.length) log('  Nothing to ask again.');

  let directorCode = null;
  if (!dryRun && !args.flag('--no-director')) {
    log('\nDirector: rerunning it, so anything missing is made again (it changes nothing that is there).');
    const directorArgs = ['--base', c.base.toString().replace(/\/$/, ''), '--mode', c.mode, '--timeout', String(c.timeoutSeconds), ...(c.mode === 'demo' ? ['--token-env', c.tokenVariable] : [])];
    directorCode = await runDirector(directorArgs, null, json ? { ...out, outStream: process.stderr } : out, { env });
  }

  const after = dryRun ? before : await freshness(client, persona, withinHours);
  const failed = renewed.filter(r => r.outcome === 'not asked again');
  const fresh = !after.needsRefresh;
  const age = await estateDayCheck(client, now);
  const reviewLate = Boolean(age.configurationReviewLate);
  if (json) {
    out.log(JSON.stringify({ mode: c.mode, dryRun, withinHours, before: before.counts, renewed, directorExit: directorCode, after: after.counts, fresh, estateDays: age.days, configurationReviewLate: reviewLate }, null, 2));
  } else {
    out.log('');
    out.log('Renewed: ' + renewed.filter(r => r.outcome === 'asked again').length + ' asked again, ' + renewed.filter(r => r.outcome === 'already asked again').length
      + ' already asked again, ' + (dryRun ? renewed.filter(r => r.outcome === 'would ask again').length + ' would be asked again, ' : '') + failed.length + ' not asked again.');
    if (directorCode !== null) out.log('Director: ' + (directorCode === 0 ? 'every step done' : 'exit ' + directorCode));
    out.log(dryRun ? 'Dry run: nothing was written.' : fresh ? 'After: every story approval request has more than ' + withinHours + ' hours left. The demo is fresh.'
      : 'After: ' + count(after.counts.expired, 'request is still expired', 'requests are still expired') + ' and ' + count(after.counts.expiresSoon, 'expires', 'expire') + ' within ' + withinHours + ' hours.');
    if (reviewLate) out.log('Warning: ' + age.lines.join(' ') + ' A refresh asks the requests again; it cannot move that review.');
  }
  return failed.length || (directorCode !== null && directorCode !== 0) || (!dryRun && !fresh) ? 1 : 0;
}
