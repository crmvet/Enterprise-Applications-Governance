// sandbox.mjs: "demo sandbox rebuild", the rebuild of a demo install on Azure (a "sandbox"), in seven steps:
//   files      the role binding patch and the rows the seed writes: the demo's own files, with the estate's dates moved
//              to the demo day (estate.mjs: --demo-day, default today; --fixed-dates keeps them as written), plus the
//              install's extra bindings and rows when it has any (--extra-binding, --extra-rows), written to --folder;
//   reset      delete the database, so the provision creates it empty;
//   provision  azd provision --no-state with the persona switch on (after a reset the templates are unchanged, so a
//              plain provision would skip the deployment that creates the database);
//   deploy     build the web app with the project's own hook script, then azd deploy, then health, config.json and the
//              web app the install serves at /app/, which must be this build. azd runs the project's prepackage hook
//              around "azd package", the command it is named for, and a bare "azd deploy" did not run it in wave 5, so
//              the install served the web app of an earlier build beside the new server. The build and the deploy run
//              with umask 022 on Linux and macOS, because the Functions package keeps file modes. azd deploy runs
//              the template's post-deploy hook, the migrations once more, so a deploy over an existing database
//              migrates it and fills the columns of rows an older build wrote during the deploy;
//   seed       the demo estate, through the seed command in the Demo environment, over the install's database;
//   director   the demo director in dev mode, through a local server on loopback whose store is the install's database
//              and whose web root is this tree's web app: the development personas carry the same fictional object
//              IDs and groups as the demo personas, so the rows are the ones the persona switch would write, and no
//              person's token is handled;
//   check      the install's health, config.json and web app, then "demo check" through the same local server, with
//              the --extra-binding file when there is one, so the install's own groups are named and left out of what
//              the check counts (wave 5).
// Every value comes from the azd environment (azd env get-values, in src/adapters/azure), or from --env-file. Every
// command is printed before it runs, with $NAME in place of each value, so no value of the install is printed. The
// output of az, azd, dotnet and the build goes to <step>.log in --folder as it is, the one full record of a run, which
// stays on the machine that ran it (the default folder is git-ignored). What the kit shows of it (shownLines) leaves
// out azd's lines that name the install, writes each value of the azd environment as $NAME and the names Bicep derives
// as <resource>, and leaves out IDs, URLs and addresses. Local paths are printed relative to src/adapters/azure, with
// an azd environment's folder as <env>, or as "<folder>/<file>" outside the source tree (shownPath).
// --dry-run prints the commands and runs nothing: no az, azd or dotnet command, no file written. A real run deletes a
// database and writes through the persona switch, so it needs --yes, whatever --steps says, and it stops before its
// first step unless PRODUCT_DEMO is true in the azd environment (security review: the demo check used to sit
// inside the provision step, after the reset had deleted the database).
import { spawn, spawnSync } from 'node:child_process';
import { closeSync, existsSync, mkdirSync, openSync, readFileSync, writeFileSync } from 'node:fs';
import { homedir } from 'node:os';
import { basename, isAbsolute, join, relative, resolve } from 'node:path';
import { UsageError } from './args.mjs';
import { readPersonas } from './client.mjs';
import { estateMove, estateMoveText } from './estate.mjs';
import { sameWebBuild, webEntry } from './local.mjs';
import { moveDates } from '../../../adapters/azure/seed/estate-dates.mjs';
import { historyOf, seedWorld } from './estate.mjs';
import { AZURE, DIRECTOR, KIT, SEED, SERVER_DLL, SRC, WEB_APP } from './paths.mjs';

export const STEPS = ['files', 'reset', 'provision', 'deploy', 'seed', 'director', 'check'];

// The azd environment values the rebuild reads. PRODUCT_DEMO must be true: the rebuild is for a demo install only.
export const VALUES = ['AZURE_RESOURCE_GROUP', 'AZURE_SQL_SERVER_NAME', 'AZURE_SQL_SERVER_FQDN', 'AZURE_SQL_DATABASE_NAME', 'PRODUCT_PUBLIC_BASE_URL', 'PRODUCT_DEMO'];

const SQL_ENV = {
  Product__Store__Provider: 'sqlserver',
  ConnectionStrings__Product: 'Server=tcp:${AZURE_SQL_SERVER_FQDN},1433;Database=${AZURE_SQL_DATABASE_NAME};Authentication=Active Directory Default;Encrypt=True;TrustServerCertificate=False;Connect Timeout=60;',
  // The local commands sign in to Azure SQL as the person signed in to the Azure CLI.
  AZURE_TOKEN_CREDENTIALS: 'AzureCliCredential',
};

// How long the deploy and check steps wait for the install to serve this build of the web app: Flex Consumption
// served an old instance for minutes after a deploy (wave 4b).
const WEB_BUILD_WAIT = { every: 20000, upTo: 300000 };

// "KEY=value" or KEY="value" lines, as azd env get-values prints them.
export function parseEnvValues(text) {
  const values = {};
  for (const line of String(text).split(/\r?\n/)) {
    const m = /^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*)\s*$/.exec(line);
    if (!m) continue;
    let v = m[2];
    if ((v.startsWith('"') && v.endsWith('"')) || (v.startsWith('\'') && v.endsWith('\''))) v = v.slice(1, -1);
    values[m[1]] = v;
  }
  return values;
}

// ${NAME} in a template, as printed ("$NAME") and as run (the value). A command argument may also be a local path or
// a value given on the command line, { path, shown }: printed as shown, run as the path.
const shown = t => (t && typeof t === 'object' ? t.shown : String(t).replace(/\$\{([A-Z0-9_]+)\}/g, '$$$1'));
const filled = (t, values) => (t && typeof t === 'object' ? t.path : String(t).replace(/\$\{([A-Z0-9_]+)\}/g, (_, n) => {
  if (values[n] === undefined || values[n] === '') throw new UsageError('The azd environment has no value for ' + n + '.');
  return values[n];
}));

// A local path relative to src/adapters/azure, where every command runs, when it is inside the source tree; else null.
function treePath(path) {
  const fromSrc = relative(SRC, path);
  if (fromSrc && !fromSrc.startsWith('..') && !isAbsolute(fromSrc)) return relative(AZURE, path).replace(/\\/g, '/') || '.';
  return null;
}

// A local path as printed (QA, wave 4b): relative to src/adapters/azure when the path is inside the source tree;
// otherwise the fallback, such as "<folder>/sandbox-world.json". So no checkout path, drive letter or home folder
// reaches a shared screen or a recording. A folder right under .azure/ is an azd environment's own folder, named after
// the environment, so it is printed as <env>; the kit's default work folder, .azure/demo-kit, keeps its name.
export function shownPath(path, fallback) {
  const inTree = treePath(path);
  return inTree === null ? fallback : inTree.replace(/^\.azure\/(?!demo-kit\/)[^/]+\//, '.azure/<env>/');
}
const quote = a => (/[\s;"'$]/.test(a) ? '"' + a.replace(/"/g, '\\"') + '"' : a);

// What a log line may show: no ID, no URL, no account, no address. An account is a sign-in name in the form of an
// e-mail address, as an Azure authorization error names the signed-in operator ("The client 'name@domain' ..."); its
// last label is letters, so a package and its version ("react@18.3.1") stays as written.
export function redact(line) {
  return String(line)
    .replace(/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi, '<id>')
    .replace(/https?:\/\/[^\s"')]+/gi, '<url>')
    .replace(/\b[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}\b/g, '<account>')
    .replace(/\b[a-z0-9-]+\.(database\.windows\.net|azurewebsites\.net|vault\.azure\.net)\b/gi, '<host>')
    .replace(/\b\d{1,3}(\.\d{1,3}){3}\b/g, '<address>');
}

// ---------------------------------------------------------------------------------------------------------------
// What the kit shows of a command's output
// ---------------------------------------------------------------------------------------------------------------

// azd's lines that name the install: its success lines (each followed by the resource group and a portal link), the
// resource group, its "(✓) Done:" lines (each names a resource it made), the subscription, the location and an
// endpoint.
const NAMES_THE_INSTALL = [/^\s*SUCCESS:/, /resource group/i, /^\s*\(.\)\s*Done:/, /^\s*Subscription:/, /^\s*Location:/, /^\s*-?\s*Endpoint:/, /Azure Portal/i];
// A failure keeps every line, so azd's subscription and location lines are rewritten instead: the subscription line
// keeps the subscription's display name, which is not a value of the azd environment.
const REWRITTEN = [[/^(\s*)Subscription:.*$/, '$1Subscription: <subscription>'], [/^(\s*)Location:.*$/, '$1Location: <location>']];
// The seed's own line names the store: "Seeded azuresql:<server>/<database>: working-set version 1 (<hash>), N rows."
const SEEDED = /^(\s*)Seeded \S+: /;
// The names Bicep derives from the resource token (uniqueString: 13 lower-case letters and digits), which are not
// values of the azd environment: func-, plan-, appi-, log-, kv-, sql- and id-directory- with the token, and the
// storage account, st with a token that holds a digit, so no English word is hit.
const BICEP_NAME = /\b(?:(?:func|plan|appi|log|kv|sql|id-directory)-[a-z0-9]{13}|st(?=[a-z]*\d)[a-z0-9]{13})\b/g;
// A storage account whose token is all letters (about one install in 70): st and 13 letters is replaced when another
// derived name in the same output or a value gives its token away, or when its own line names a storage account.
// Every derived name shares the token, so a storage name left on screen would give the others too.
const TOKEN_OF = /\b(?:func|plan|appi|log|kv|sql|id-directory)-([a-z0-9]{13})\b/gi;
const STORAGE_NAME = /\bst([a-z0-9]{13})\b/gi;
const STORAGE_LINE = /storage/i;
const NOT_A_STORAGE_NAME = new Set(['storageaccounts']);
// The resource tokens a text and the azd values give away, in lower case.
function tokensOf(text, values) {
  const tokens = new Set();
  const all = [String(text ?? ''), ...(values && typeof values === 'object' ? Object.values(values).map(String) : [])];
  for (const t of all) for (const m of t.matchAll(TOKEN_OF)) tokens.add(m[1].toLowerCase());
  return tokens;
}
// Terminal colors, which azd may print.
const ANSI = /\u001b\[[0-9;?]*[A-Za-z]/g;

// A value of the azd environment is replaced when it could name the install: 4 characters or more, and not true,
// false or a number. The values that name the install (VALUES but PRODUCT_DEMO, and AZURE_ENV_NAME) are replaced
// whatever their length, because azd allows an environment name of a few characters and its deployment IDs carry it
// ("deployments/<env>-<timestamp>"); one under 4 characters only as a whole word, so "dev" never hits "device".
const ALWAYS = new Set([...VALUES.filter(n => n !== 'PRODUCT_DEMO'), 'AZURE_ENV_NAME']);
const plainValue = v => !/^(true|false)$/i.test(v.trim()) && !/^[+-]?\d+(\.\d+)?$/.test(v.trim());
const replaceable = (v, name = '') => typeof v === 'string' && v.trim().length > 0 && plainValue(v) && (v.trim().length >= 4 || ALWAYS.has(name));
const escapeRe = s => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
const patterns = new WeakMap();

// Every value of the azd environment in the text as $NAME, longest value first, in one pass, ignoring case (Azure
// names ignore case, and some tools print them in lower or upper case). A $NAME already in the text is left as it is.
export function replaceValues(text, values) {
  if (!values || typeof values !== 'object') return String(text);
  let p = patterns.get(values);
  if (!p) {
    const names = new Map();
    const rank = n => (VALUES.includes(n) ? VALUES.indexOf(n) : VALUES.length);
    for (const [name, v] of Object.entries(values).sort(([a], [b]) => rank(a) - rank(b) || a.localeCompare(b))) {
      if (replaceable(v, name) && !names.has(v.toLowerCase())) names.set(v.toLowerCase(), name);
    }
    const alternatives = [...names.keys()].sort((a, b) => b.length - a.length)
      .map(v => (v.length >= 4 ? escapeRe(v) : '(?<![A-Za-z0-9])' + escapeRe(v) + '(?![A-Za-z0-9])'));
    p = { names, re: alternatives.length ? new RegExp('\\$[A-Za-z_][A-Za-z0-9_]*|' + alternatives.join('|'), 'gi') : null };
    patterns.set(values, p);
  }
  if (!p.re) return String(text);
  return String(text).replace(p.re, m => (p.names.has(m.toLowerCase()) ? '$' + p.names.get(m.toLowerCase()) : m));
}

// The kit's absolute src folder, with either slash, as "src": a checkout path names a person's folders.
const SRC_FORMS = [...new Set([SRC, SRC.replace(/\\/g, '/'), SRC.replace(/\//g, '\\')])].sort((a, b) => b.length - a.length);
const SRC_RE = new RegExp('(?:' + SRC_FORMS.map(escapeRe).join('|') + ')(?![A-Za-z0-9_])', 'gi');
// The home folder, with either slash, as "~": an npm or dotnet error names its cache under it (".npm/_logs",
// "AppData\Local\npm-cache", ".nuget"), and on Windows the folder carries the person's account name. Replaced after
// the src folder, which is often under it. A home of the root folder alone is left out.
const HOME = homedir();
const HOME_FORMS = HOME && HOME.replace(/[\\/]+$/, '').length > 1
  ? [...new Set([HOME, HOME.replace(/\\/g, '/'), HOME.replace(/\//g, '\\')])].sort((a, b) => b.length - a.length)
  : [];
const HOME_RE = HOME_FORMS.length ? new RegExp('(?:' + HOME_FORMS.map(escapeRe).join('|') + ')(?![A-Za-z0-9_])', 'gi') : null;

// One line as the kit shows it: the src folder as "src" (first, so a value that a checkout path holds cannot break the
// match), the home folder as "~", each value as $NAME, each name Bicep derives as <resource> (a storage account with
// an all-letter token too, by the tokens of the whole output), then redact().
function shownLine(line, values, tokens = tokensOf(line, values)) {
  let text = String(line).replace(ANSI, '').replace(SRC_RE, 'src');
  if (HOME_RE) text = text.replace(HOME_RE, '~');
  text = replaceValues(text, values).replace(BICEP_NAME, '<resource>');
  const storageLine = STORAGE_LINE.test(text);
  text = text.replace(STORAGE_NAME, (m, token) => (tokens.has(token.toLowerCase()) || (storageLine && !NOT_A_STORAGE_NAME.has(m.toLowerCase())) ? '<resource>' : m));
  return redact(text);
}

// The lines the kit shows of a command's output. With filter (a command that succeeded), azd's lines that name the
// install are left out and the seed's line names "the install's database"; a failure's lines are all kept, so its
// error stays readable, with azd's subscription and location lines rewritten. Every line then goes through shownLine,
// with the resource tokens of the whole output. The step's log keeps the output as it was.
export function shownLines(text, values = null, { filter = true } = {}) {
  const lines = String(text ?? '').replace(ANSI, '').split(/\r\n|\r|\n/).filter(l => l.trim());
  const kept = filter ? lines.filter(l => !NAMES_THE_INSTALL.some(p => p.test(l))) : lines;
  const tokens = tokensOf(text, values);
  return kept.map(l => shownLine(REWRITTEN.reduce((s, [re, to]) => s.replace(re, to), l).replace(SEEDED, '$1Seeded the install\'s database: '), values, tokens));
}

// ---------------------------------------------------------------------------------------------------------------
// The plan
// ---------------------------------------------------------------------------------------------------------------

// The plan: for each step, its actions. An action is a command (printed and run) or a check the kit does itself.
// platform: the machine the commands run on (process.platform by default; a test fixes it).
export function plan(options) {
  const { folder, port, timeout, clientIp, binding, rows, extraBinding, extraRows, platform = process.platform } = options;
  const rel = p => relative(AZURE, p).replace(/\\/g, '/') || '.';
  const dll = rel(SERVER_DLL);
  const outFiles = { binding: join(folder, 'sandbox-binding.patch.json'), rows: join(folder, 'sandbox-world.json') };
  // A command argument for a local file: run as the path relative to src/adapters/azure (every command runs there)
  // inside the source tree, or as the full path outside it; printed as shownPath prints it, or as the fallback.
  const fileArg = (p, fallback) => ({ path: treePath(p) ?? p, shown: shownPath(p, fallback) });
  const shownArg = a => (typeof a === 'object' ? a.shown : a);
  const out = { binding: fileArg(outFiles.binding, '<folder>/sandbox-binding.patch.json'), rows: fileArg(outFiles.rows, '<folder>/sandbox-world.json') };
  const base = 'http://127.0.0.1:' + port;
  const cmd = (title, command, args, extra = {}) => ({ kind: 'command', title, command, args, cwd: AZURE, ...extra });
  const own = (title, run) => ({ kind: 'own', title, run });
  const windows = platform === 'win32';
  // The Functions package keeps file modes, so the web app and the package are built with umask 022 off Windows.
  const modes = windows ? {} : { umask: 0o022 };
  return {
    files: {
      why: 'the binding and the rows the seed writes',
      actions: [own('write ' + shownArg(out.binding) + ' and ' + shownArg(out.rows) + ' from ' + shownPath(binding, 'the --binding file') + ' and ' + shownPath(rows, 'the --rows file')
        + (extraBinding ? ', with the bindings of ' + shownPath(extraBinding, 'the --extra-binding file') : '')
        + (extraRows ? ', with the rows of ' + shownPath(extraRows, 'the --extra-rows file') : ''), 'files')],
    },
    reset: {
      why: 'delete the database, so the provision creates it empty',
      actions: [cmd('delete the database', 'az', ['sql', 'db', 'delete', '--resource-group', '${AZURE_RESOURCE_GROUP}', '--server', '${AZURE_SQL_SERVER_NAME}', '--name', '${AZURE_SQL_DATABASE_NAME}', '--yes'])],
    },
    provision: {
      why: 'create the database again and apply the migrations, with the persona switch on and the daily check at 06:00 UTC',
      actions: [
        cmd('turn the persona switch on', 'azd', ['env', 'set', 'PRODUCT_DEMO_PERSONAS', 'true']),
        // The daily check (the due-state refresh, then the day's State Snapshot, wave 8) runs only when the install names
        // its hour; the sandbox runs it at 06:00 UTC, so its Reporting page gains a snapshot each day by itself.
        cmd('run the daily check at 06:00 UTC', 'azd', ['env', 'set', 'PRODUCT_DUE_STATE_REFRESH_HOUR_UTC', '6']),
        ...(clientIp ? [cmd('let this machine through the SQL firewall for the migration', 'azd', ['env', 'set', 'SQL_CLIENT_IP_ADDRESS', { path: clientIp, shown: '<this machine>' }])] : []),
        // --no-state: after a reset the templates are unchanged, and azd would skip the deployment that creates the database.
        cmd('provision, forcing the deployment', 'azd', ['provision', '--no-prompt', '--no-state']),
      ],
    },
    deploy: {
      why: 'build the web app (azd deploy does not run the project\'s prepackage hook), deploy (then azd applies the migrations again, the template\'s post-deploy hook), and check that the install serves this build',
      actions: [
        windows
          ? cmd('build the web app (azd deploy does not run the project\'s prepackage hook)', 'pwsh', ['-NoProfile', '-File', './infra/hooks/build-web-app.ps1'], modes)
          : cmd('build the web app (azd deploy does not run the project\'s prepackage hook)', 'sh', ['./infra/hooks/build-web-app.sh'], modes),
        // azd deploy runs the template's post-deploy hook, which applies the migrations once more after the code is
        // deployed: from schema version 11 each run fills the promoted columns, and a deploy over a database at an
        // older version migrates it (azure.yaml, sql/README.md "The order of an upgrade").
        cmd('deploy, then the migrations again (the template\'s post-deploy hook)', 'azd', ['deploy', '--no-prompt'], modes),
        own('wait for ${PRODUCT_PUBLIC_BASE_URL}/health/ready, then read /app/config.json (demo true and every persona offered) and /app/ (the web app of this build)', 'public-health'),
      ],
    },
    seed: {
      why: 'the fictional demo estate, in the Demo environment',
      actions: [
        cmd('build the Release server', 'dotnet', ['build', 'Product.Azure.Server/Product.Azure.Server.csproj', '-c', 'Release', '--nologo', '-v', 'minimal']),
        cmd('seed', 'dotnet', [dll, 'seed', '--environment', 'Demo', '--preset', 'balanced', '--binding', out.binding, '--rows', out.rows], { env: SQL_ENV }),
      ],
    },
    director: {
      why: 'the story\'s open work, made live through the engine as the personas',
      actions: [
        own('start a local server on ' + base + ' over the install\'s database: Development, development identity, demo flag, directory mode Demo, this tree\'s web app', 'local-start'),
        cmd('run the demo director', 'node', [rel(DIRECTOR), '--base', base, '--timeout', String(timeout)]),
      ],
    },
    check: {
      why: 'the install answers with this build, and every scenario is ready',
      actions: [
        own('read ${PRODUCT_PUBLIC_BASE_URL}/health/ready, /app/config.json and /app/ (the web app of this build)', 'public-health'),
        own('start the local server over the install\'s database, unless the director step started it', 'local-start'),
        cmd('demo check through the local server', 'node', [rel(join(KIT, 'demo.mjs')), 'check', '--base', base, '--timeout', String(timeout),
          ...(extraBinding ? ['--extra-binding', fileArg(extraBinding, '<extra-binding-file>')] : [])]),
      ],
    },
    // The server resolves a relative RootPath against its content root, the folder it starts in (src/adapters/azure),
    // and then its own bin folder; appsettings.Development.json's value counts from the server project's folder, so
    // the argument names the same dist/app from here.
    localServer: { base, port, args: [dll, '--environment', 'Development', '--urls', base, '--Product:DevIdentity:Enabled=true', '--Product:Directory:Mode=Demo', '--Product:WebApp:Demo=true', '--Product:WebApp:RootPath=' + rel(WEB_APP)], env: SQL_ENV },
    outFiles,
  };
}

// The line printed for a command: "$ " with the environment it sets, the command and its arguments, each value as
// $NAME. values: the azd environment once it is read (null in a dry run without --env-file).
export function commandLine(action, values = null) {
  const env = Object.entries(action.env ?? {}).map(([k, v]) => k + '=' + quote(shown(v))).join(' ');
  return replaceValues('    $ ' + (env ? env + ' ' : '') + [action.command, ...action.args.map(a => quote(shown(a)))].join(' ') + (action.cwd !== AZURE ? '   (in ' + relative(AZURE, action.cwd).replace(/\\/g, '/') + ')' : ''), values);
}

// The files step: the binding patch and the rows, with the extras added. Returns the counts; writes only when asked.
// days: the estate's dates move by that many days (estate.mjs), in the demo binding and rows only; the install's own
// extras are kept as written. history: the estate's six months of history (seed/demo-history.json, wave 8), added after
// the demo rows with the same move; null with --no-history.
export function buildFiles({ binding, rows, extraBinding, extraRows, days = 0, history = null }, write) {
  const read = (file, what) => {
    try {
      return JSON.parse(readFileSync(file, 'utf8'));
    } catch (e) {
      throw new UsageError('Cannot read ' + what + ' ' + file + ': ' + e.message);
    }
  };
  const patch = moveDates(read(binding, 'the binding patch'), days);
  read(rows, 'the rows');
  if (history) read(history, 'the history');
  const world = seedWorld({ rows, history }, days);
  let own = 0;
  if (extraBinding) {
    const extra = read(extraBinding, 'the extra bindings');
    own = (extra.bindingOperations ?? []).filter(o => o.entity === 'role-group-binding').length;
    patch.bindingOperations = [...(patch.bindingOperations ?? []), ...(extra.bindingOperations ?? [])];
    patch.description = 'Demo install binding: the demo binding with the install\'s own extra bindings. Local file only, never committed.';
  }
  if (extraRows) {
    const extra = read(extraRows, 'the extra rows');
    const ids = new Set((world.rows ?? []).map(r => String(r.id).toLowerCase()));
    for (const r of extra.rows ?? []) {
      if (ids.has(String(r.id).toLowerCase())) throw new UsageError('An extra row reuses the ID of a demo row: ' + r.entity + ' ' + r.id + '.');
    }
    world.rows = [...(world.rows ?? []), ...(extra.rows ?? [])];
  }
  const bindings = (patch.bindingOperations ?? []).filter(o => o.entity === 'role-group-binding');
  const counts = { roles: new Set(bindings.map(b => b.values?.roleKey)).size, bindings: bindings.length, own, rows: (world.rows ?? []).length };
  if (write) {
    writeFileSync(write.binding, JSON.stringify(patch, null, 2) + '\n');
    writeFileSync(write.rows, JSON.stringify(world, null, 2) + '\n');
  }
  return counts;
}

// "15 roles in 18 bindings (3 of them the install's own, from the --extra-binding file), and 919 rows".
export function countsText(counts) {
  const own = counts.own ? ' (' + counts.own + ' of them the install\'s own, from the --extra-binding file)' : '';
  return counts.roles + ' roles in ' + counts.bindings + ' bindings' + own + ', and ' + counts.rows + ' rows';
}

function readValues(args, out, dryRun, runner) {
  const envFile = args.text('--env-file');
  if (envFile) return parseEnvValues(readFileSync(envFile, 'utf8'));
  if (dryRun) return null;
  out.log('  $ azd env get-values');
  const r = runner.spawnSync('azd', ['env', 'get-values'], { cwd: AZURE, encoding: 'utf8', shell: process.platform === 'win32' });
  if (r.status !== 0) throw new Error('azd env get-values failed. Select the environment with "azd env select <name>" in src/adapters/azure, and sign in with "azd auth login".');
  return parseEnvValues(r.stdout);
}

const sleep = ms => new Promise(r => setTimeout(r, ms));

// The demo-only check (security review, wave 4): every real run, whatever its steps, stops before the first one unless the selected
// azd environment says PRODUCT_DEMO=true.
export const DEMO_ONLY = 'PRODUCT_DEMO is not true in the azd environment, so this is not a demo install. The rebuild stops before its first step, and nothing ran.';

// runner: the child process functions, so a test can prove which commands a run would start (none, when it stops).
// options, for the kit's tests: platform (the machine the commands are planned for), webIndex (the index.html of this
// tree's web app, src/ui/harness/dist/app/index.html by default) and webWait ({ every, upTo, wait }: how often and how
// long the deploy and check steps ask /app/ for this build, and the wait between asks).
export async function sandbox(args, out, runner = { spawnSync, spawn }, options = {}) {
  if (args.words[1] !== 'rebuild') throw new UsageError('demo sandbox rebuild [--dry-run] [--steps ' + STEPS.join(',') + '] [--yes]');
  if (args.has('--made-days-ago')) throw new UsageError('--made-days-ago is for a local run only ("demo local up"): a demo install\'s server keeps the real clock. Use --demo-day for a store made before the demo.');
  const dryRun = args.flag('--dry-run');
  const steps = args.text('--steps') ? args.text('--steps').split(',').map(s => s.trim()).filter(Boolean) : STEPS;
  for (const s of steps) if (!STEPS.includes(s)) throw new UsageError('Unknown step "' + s + '". The steps: ' + STEPS.join(', ') + '.');
  const ordered = STEPS.filter(s => steps.includes(s));
  if (!dryRun && !args.flag('--yes')) {
    throw new UsageError('A rebuild deletes the install\'s database and writes the story through the persona switch. Pass --yes to run it, or --dry-run to see the commands.');
  }
  const folder = resolve(args.text('--folder', join(AZURE, '.azure', 'demo-kit')));
  const settings = {
    folder,
    port: args.number('--local-port', 5099, { min: 1024, max: 65535 }),
    timeout: args.number('--timeout', 240, { min: 5, max: 3600 }),
    clientIp: args.text('--client-ip'),
    binding: resolve(args.text('--binding', join(SEED, 'demo-binding.patch.json'))),
    rows: resolve(args.text('--rows', join(SEED, 'demo-estate.json'))),
    history: historyOf(args, SEED),
    extraBinding: args.text('--extra-binding') ? resolve(args.text('--extra-binding')) : null,
    extraRows: args.text('--extra-rows') ? resolve(args.text('--extra-rows')) : null,
    platform: options.platform ?? process.platform,
  };
  // The estate's dates, moved to the demo day (--demo-day, default today; --fixed-dates keeps them as written).
  const move = estateMove(args);
  settings.days = move.days;
  if (settings.clientIp && !/^\d{1,3}(\.\d{1,3}){3}$/.test(settings.clientIp)) throw new UsageError('--client-ip takes an IPv4 address.');
  const p = plan(settings);
  const web = { webIndex: options.webIndex ?? join(WEB_APP, 'index.html'), ...WEB_BUILD_WAIT, wait: sleep, ...(options.webWait ?? {}) };

  out.log('Demo sandbox rebuild' + (dryRun ? ' (dry run: nothing runs, nothing is written)' : '') + '. Steps: ' + ordered.join(', ') + '.');
  out.log('Values from the azd environment of src/adapters/azure' + (args.text('--env-file') ? ' (here from --env-file)' : '') + ': ' + VALUES.join(', ') + '.');
  if (process.platform === 'win32') out.log('Note: on Windows with Smart App Control, the dotnet steps may be blocked; run the rebuild in WSL, Linux or macOS.');
  const values = readValues(args, out, dryRun, runner);
  if (dryRun && !args.text('--env-file')) out.log('    $ azd env get-values');
  out.log('\n0. demo only: stop unless PRODUCT_DEMO is true, before any step runs');
  if (values && values.PRODUCT_DEMO !== 'true') {
    if (dryRun) {
      out.log('    - PRODUCT_DEMO is not true: a real run would stop here, and run nothing');
    } else {
      out.error('\ndemo: ' + DEMO_ONLY);
      return 1;
    }
  } else if (values) {
    out.log('    - PRODUCT_DEMO is true');
  }
  if (!dryRun) mkdirSync(folder, { recursive: true });

  let server = null;
  const lastLocal = Math.max(ordered.lastIndexOf('director'), ordered.lastIndexOf('check'));
  let failed = null;
  try {
    for (const [index, step] of ordered.entries()) {
      out.log('\n' + (index + 1) + '. ' + step + ': ' + p[step].why);
      for (const action of p[step].actions) {
        if (action.kind === 'command') {
          out.log(commandLine(action, values));
          if (dryRun) continue;
          const code = runLogged(action, values, join(folder, step + '.log'), out, runner);
          if (code !== 0) throw new Error(step + ': "' + action.title + '" failed (exit ' + code + '). The log: ' + shownPath(join(folder, step + '.log'), '<folder>/' + step + '.log'));
          continue;
        }
        out.log('    - ' + replaceValues(shown(action.title), values));
        if (dryRun) {
          if (action.run === 'files') {
            const counts = buildFiles(settings, null);
            out.log('      would write ' + countsText(counts));
            out.log('      ' + estateMoveText(move));
          }
          if (action.run === 'local-start' && !server) {
            out.log(replaceValues('    $ ' + Object.entries(p.localServer.env).map(([k, v]) => k + '=' + quote(shown(v))).join(' ') + ' dotnet ' + p.localServer.args.join(' ') + '   (in the background; stopped by its PID after the last step that uses it)', values));
            server = { dry: true };
          }
          continue;
        }
        if (action.run === 'files') {
          const counts = buildFiles(settings, p.outFiles);
          out.log('      wrote ' + countsText(counts));
          out.log('      ' + estateMoveText(move));
        } else if (action.run === 'public-health') {
          await publicHealth(values, out, web);
        } else if (action.run === 'local-start' && !server) {
          server = await startLocal(p.localServer, values, folder, out, runner);
        }
      }
      if (index === lastLocal && server && !server.dry) {
        stopLocal(server, out);
        server = null;
      }
    }
    if (dryRun && server) out.log('\n    - stop the local server by its PID');
  } catch (e) {
    failed = e;
  } finally {
    if (server && !server.dry) stopLocal(server, out);
  }
  if (failed) {
    out.error('\ndemo: ' + (failed instanceof UsageError ? replaceValues(failed.message, values) : shownLine(failed.message, values)));
    return 1;
  }
  out.log('\n' + (dryRun ? 'Dry run done: nothing ran.' : 'Rebuild done. Before a demo days away, run "demo refresh" for its expired requests. It moves no dates: rebuild with --demo-day when the estate must read as on the demo day.'));
  return 0;
}

// Runs one command, appends its whole output to the step's log, and shows the last 8 lines that shownLines keeps (a
// failure's lines unfiltered), then, after a 0 exit, one line that says where the full output is.
function runLogged(action, values, logFile, out, runner) {
  const env = { ...process.env, DOTNET_CLI_TELEMETRY_OPTOUT: '1', DOTNET_NOLOGO: '1' };
  for (const [k, v] of Object.entries(action.env ?? {})) env[k] = filled(v, values);
  const args = action.args.map(a => filled(a, values));
  // spawnSync takes no umask, and a "sh -c" around the command would change the printed command, so the kit sets its
  // own mask for the call; the child inherits it.
  const mask = action.umask !== undefined && process.platform !== 'win32' ? process.umask(action.umask) : null;
  // The mask covers every file the command writes (for azd, its own files among them), so an operator whose mask is
  // stricter is told before each command that carries it; the note names azd's own files only on azd's command. The
  // step log keeps the operator's mask: it is written after the mask is put back.
  if (mask !== null && (mask & ~action.umask & 0o777) !== 0) {
    out.log('      note: this command runs with umask ' + action.umask.toString(8).padStart(3, '0') + ' in place of the shell\'s ' + mask.toString(8).padStart(3, '0') + ', so the files it writes' + (action.command === 'azd' ? ', azd\'s own among them,' : '') + ' can be read by group and others');
  }
  let r;
  try {
    r = runner.spawnSync(action.command, args, {
      cwd: action.cwd, env, encoding: 'utf8', maxBuffer: 256 * 1024 * 1024,
      shell: process.platform === 'win32' && (action.command === 'az' || action.command === 'azd'),
    });
  } finally {
    if (mask !== null) process.umask(mask);
  }
  const text = (r.stdout ?? '') + (r.stderr ?? '');
  writeFileSync(logFile, text, { flag: 'a' });
  const code = r.error ? 1 : r.status ?? 1;
  for (const line of shownLines(text, values, { filter: code === 0 }).slice(-8)) out.log('      ' + line);
  if (r.error) out.error('      cannot start ' + action.command + ': ' + shownLine(r.error.message, values));
  if (code === 0) out.log('      ' + action.command + ': done; the full output is in ' + shownPath(logFile, '<folder>/' + basename(logFile)));
  return code;
}

async function publicHealth(values, out, web) {
  const base = filled('${PRODUCT_PUBLIC_BASE_URL}', values).replace(/\/$/, '');
  let status = 0;
  for (let i = 0; i < 6 && status !== 200; i++) {
    try {
      status = (await fetch(base + '/health/ready', { signal: AbortSignal.timeout(60000) })).status;
    } catch {
      status = 0;
    }
  }
  if (status !== 200) throw new Error('The install did not answer /health/ready with 200 (last answer ' + status + ').');
  const config = await (await fetch(base + '/app/config.json', { signal: AbortSignal.timeout(60000) })).json();
  const expected = readPersonas().length;
  const offered = (config.demoPersonas ?? []).length;
  out.log('      ready 200; config.json: demo ' + config.demo + ', ' + offered + ' of ' + expected + ' personas');
  if (config.demo !== true || offered !== expected) throw new Error('config.json does not show a demo install with every persona.');
  await servedWebBuild(base, out, web);
}

const entryName = entry => (entry ? basename(entry) : 'no entry script');

// Asks <base>/app/ until it names the same entry script as this tree's built index.html, every `every` ms for up to
// `upTo` ms, because Flex Consumption may serve an old instance for minutes after a deploy. Every kit check reads the
// API, so without this an install could serve the web app of an earlier build unseen (wave 5).
export async function servedWebBuild(base, out, { webIndex = join(WEB_APP, 'index.html'), every = WEB_BUILD_WAIT.every, upTo = WEB_BUILD_WAIT.upTo, wait = sleep } = {}) {
  let local;
  try {
    local = readFileSync(webIndex, 'utf8');
  } catch {
    throw new Error('This tree\'s web app is not built (' + shownPath(webIndex, 'its dist/app/index.html') + '): the deploy step builds it, or run "npm run build:app" in src/ui/harness.');
  }
  const want = webEntry(local);
  if (!want) throw new Error('This tree\'s web app build names no entry script (' + shownPath(webIndex, 'its dist/app/index.html') + '): build it again.');
  let served = null;
  let status = 0;
  for (let waited = 0; ; waited += every) {
    let html = '';
    try {
      const r = await fetch(base + '/app/', { signal: AbortSignal.timeout(60000) });
      status = r.status;
      html = r.status === 200 ? await r.text() : '';
    } catch {
      status = 0;
    }
    served = webEntry(html);
    if (sameWebBuild(html, local)) {
      out.log('      /app/: the web app of this build (' + entryName(want) + ')');
      return;
    }
    if (waited + every > upTo) break;
    out.log('      /app/: ' + (served ? 'another build (' + entryName(served) + ', this build ' + entryName(want) + ')' : 'no web app build (answer ' + status + ')') + '; asking again in ' + Math.round(every / 1000) + ' seconds');
    await wait(every);
  }
  throw new Error('The install serves another build of the web app: /app/ names ' + entryName(served) + (served ? '' : ' (answer ' + status + ')') + ', and this build ' + entryName(want) + '. Deploy again, or wait for the old instance to stop and run the check step.');
}

async function startLocal(local, values, folder, out, runner) {
  const env = { ...process.env, DOTNET_CLI_TELEMETRY_OPTOUT: '1', DOTNET_NOLOGO: '1' };
  for (const [k, v] of Object.entries(local.env)) env[k] = filled(v, values);
  out.log(replaceValues('    $ ' + Object.entries(local.env).map(([k, v]) => k + '=' + quote(shown(v))).join(' ') + ' dotnet ' + local.args.join(' ') + '   (in the background)', values));
  if (!existsSync(SERVER_DLL)) throw new Error('The Release server is not built. Run the seed step first, or dotnet build in src/adapters/azure.');
  const logFile = join(folder, 'local-server.log');
  const fd = openSync(logFile, 'w');
  const child = runner.spawn('dotnet', local.args, { cwd: AZURE, env, detached: true, stdio: ['ignore', fd, fd] });
  closeSync(fd);
  child.unref();
  for (let i = 0; i < 180; i++) {
    try {
      if ((await fetch(local.base + '/health/ready', { signal: AbortSignal.timeout(5000) })).status === 200) {
        out.log('      the local server is ready, PID ' + child.pid);
        return { pid: child.pid };
      }
    } catch {
      // not yet
    }
    await sleep(1000);
  }
  try {
    process.kill(child.pid, 'SIGTERM');
  } catch {
    // gone already
  }
  throw new Error('The local server did not get ready. Its log: ' + shownPath(logFile, '<folder>/local-server.log'));
}

function stopLocal(server, out) {
  try {
    process.kill(server.pid, 'SIGTERM');
    out.log('    - stopped the local server, PID ' + server.pid);
  } catch {
    out.log('    - the local server, PID ' + server.pid + ', had stopped already');
  }
}
