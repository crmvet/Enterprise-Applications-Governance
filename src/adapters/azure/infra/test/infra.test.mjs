// Structural tests of the compiled Azure template (wave 9, W9-06-6). The infra check in tools/ci.mjs compiles
// infra/main.bicep with the Bicep CLI to a temporary ARM JSON file and runs this file with INFRA_TEMPLATE_JSON naming
// it. No packages, no sign-in, no subscription: a what-if needs a subscription and is not a CI check.
//
// Run by hand from src/: compile first, then
//   INFRA_TEMPLATE_JSON=<compiled main.json> node --test adapters/azure/infra/test/infra.test.mjs
import { test } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const INFRA = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const compiled = process.env.INFRA_TEMPLATE_JSON;
const skip = compiled ? false : 'INFRA_TEMPLATE_JSON is not set (the infra check in tools/ci.mjs compiles the template)';
const template = compiled ? JSON.parse(fs.readFileSync(compiled, 'utf8')) : null;

// Resources are an array in a template without symbolic names and an object with them; both read the same here.
const resourcesOf = t => (Array.isArray(t.resources) ? t.resources : Object.values(t.resources ?? {}));
const deployment = (t, name) =>
  resourcesOf(t).find(r => r.type === 'Microsoft.Resources/deployments' && r.name === name);
const ofType = (t, type) => resourcesOf(t).filter(r => r.type === type);
const dependsOnText = r => JSON.stringify(r.dependsOn ?? []);

const customDomain = () => {
  const d = deployment(template, 'custom-domain');
  assert.ok(d, 'the custom-domain deployment is in the template');
  return d;
};

test('customHostName exists with an empty default, and customBaseUrl stays', { skip }, () => {
  const p = template.parameters;
  assert.equal(p.customHostName?.type, 'string');
  assert.equal(p.customHostName.defaultValue, '');
  assert.equal(p.customHostName.maxLength, 253);
  assert.equal(p.customBaseUrl?.type, 'string');
  assert.equal(p.customBaseUrl.defaultValue, '');
});

test('the custom domain is deployed only when a host name is given', { skip }, () => {
  const d = customDomain();
  assert.equal(d.condition, "[not(empty(parameters('customHostName')))]");
  assert.equal(d.properties.parameters.hostName.value, "[variables('checkedHostName')]");
  assert.match(d.properties.parameters.siteName.value, /'function-app'\).*\.outputs\.name\.value/);
});

test('the binding comes first, with no certificate', { skip }, () => {
  const inner = customDomain().properties.template;
  const bindings = ofType(inner, 'Microsoft.Web/sites/hostNameBindings');
  assert.equal(bindings.length, 1, 'one binding in the custom-domain template');
  const b = bindings[0];
  assert.equal(b.properties.sslState, 'Disabled');
  assert.equal(b.properties.hostNameType, 'Verified');
  assert.equal(b.properties.customHostNameDnsRecordType, 'CName');
  assert.equal(b.properties.thumbprint, undefined);
  assert.match(b.name, /parameters\('hostName'\)/);
});

test('the site-scoped managed certificate depends on the binding and names the host', { skip }, () => {
  const inner = customDomain().properties.template;
  const certs = ofType(inner, 'Microsoft.Web/sites/certificates');
  assert.equal(certs.length, 1, 'one certificate in the custom-domain template');
  const c = certs[0];
  assert.equal(c.properties.canonicalName, "[parameters('hostName')]");
  assert.ok(c.location, 'the certificate has a location');
  assert.match(c.name, /managed-/);
  assert.match(dependsOnText(c), /Microsoft\.Web\/sites\/hostNameBindings/);
});

test('the SNI binding is a nested deployment after the certificate, with its thumbprint', { skip }, () => {
  const inner = customDomain().properties.template;
  const sni = deployment(inner, 'custom-domain-sni');
  assert.ok(sni, 'the custom-domain-sni deployment is in the custom-domain template');
  assert.match(dependsOnText(sni), /Microsoft\.Web\/sites\/certificates/);
  assert.match(sni.properties.parameters.thumbprint.value, /reference\(resourceId\('Microsoft\.Web\/sites\/certificates'.*\)\.thumbprint\]$/);
  const bindings = ofType(sni.properties.template, 'Microsoft.Web/sites/hostNameBindings');
  assert.equal(bindings.length, 1, 'one binding in the SNI template');
  assert.equal(bindings[0].properties.sslState, 'SniEnabled');
  assert.equal(bindings[0].properties.thumbprint, "[parameters('thumbprint')]");
  assert.equal(bindings[0].name, ofType(inner, 'Microsoft.Web/sites/hostNameBindings')[0].name, 'the same binding');
});

test('the outputs carry the verification ID and the host name', { skip }, () => {
  const o = template.outputs;
  assert.match(o.PRODUCT_CUSTOM_DOMAIN_VERIFICATION_ID?.value ?? '', /\.outputs\.customDomainVerificationId\.value/);
  assert.equal(o.PRODUCT_CUSTOM_DOMAIN_VERIFICATION_ID.type, 'string');
  assert.equal(o.PRODUCT_CUSTOM_HOST_NAME?.value, "[parameters('customHostName')]");
  assert.ok(o.PRODUCT_DEFAULT_HOST_NAME, 'the CNAME target stays an output');
});

test('the public base URL follows customBaseUrl first, then the host name', { skip }, () => {
  const settings = deployment(template, 'function-app-settings');
  assert.ok(settings, 'the function-app-settings deployment is in the template');
  let expr = settings.properties.parameters.publicBaseUrl.value;
  const v = /^\[variables\('([^']+)'\)\]$/.exec(expr);
  if (v) expr = template.variables[v[1]];
  assert.equal(
    expr,
    "[if(not(empty(parameters('customBaseUrl'))), parameters('customBaseUrl'), if(not(empty(parameters('customHostName'))), format('https://{0}', variables('checkedHostName')), ''))]",
  );
});

// Security review S9-10 (W9-SEC-9): the host name's format is checked before it is bound or written to the app settings.
test('a malformed customHostName fails the deployment, and the app settings wait for the binding', { skip }, () => {
  const v = template.variables;
  assert.match(v.checkedHostName, /^\[if\(variables\('customHostNameValid'\), parameters\('customHostName'\), fail\('/);
  assert.equal(v.customHostNameValid, "[or(empty(parameters('customHostName')), and(variables('customHostCharsOk'), variables('customHostLabelsOk')))]");
  assert.match(v.customHostCharsOk, /'abcdefghijklmnopqrstuvwxyz0123456789\.-'/, 'only lower-case letters, digits, dots and hyphens');
  assert.match(v.customHostLabelsOk, /greaterOrEquals\(length\(variables\('customHostLabels'\)\), 2\)/, 'two labels at least');
  assert.match(v.customHostLabelsOk, /greater\(length\(lambdaVariables\('l'\)\), 63\)/, 'a label is at most 63 characters');
  assert.match(v.customHostLabelsOk, /startsWith\(lambdaVariables\('l'\), '-'\)/);
  assert.match(v.customHostLabelsOk, /endsWith\(lambdaVariables\('l'\), '-'\)/);
  assert.equal(v.customHostLabels, "[split(parameters('customHostName'), '.')]");
  const settings = deployment(template, 'function-app-settings');
  assert.match(dependsOnText(settings), /'custom-domain'/, 'the app settings deployment depends on the custom domain');
});

// Wave 10 (W10-02): the demo presenter is off by default and reaches the app only with the demo persona switch, which
// also sets the Demo environment the app requires for it.
test('the demo presenter settings are off by default and reach the app only with the persona switch', { skip }, () => {
  const p = template.parameters;
  assert.equal(p.demoPresenterObjectId?.type, 'string');
  assert.equal(p.demoPresenterObjectId.defaultValue, '');
  assert.equal(p.demoPresenterFrom?.type, 'string');
  assert.equal(p.demoPresenterFrom.defaultValue, '');
  assert.equal(p.demoPresenterNoticesPerDay?.type, 'string');
  assert.equal(p.demoPresenterNoticesPerDay.defaultValue, '3');
  const settings = deployment(template, 'function-app-settings');
  assert.equal(settings.properties.parameters.demoPresenterObjectId.value, "[parameters('demoPresenterObjectId')]");
  assert.equal(settings.properties.parameters.demoPresenterFrom.value, "[parameters('demoPresenterFrom')]");
  assert.equal(settings.properties.parameters.demoPresenterNoticesPerDay.value, "[parameters('demoPresenterNoticesPerDay')]");
  const v = settings.properties.template.variables;
  assert.equal(v.demoPersonasOn, "[and(and(equals(parameters('demo'), 'true'), equals(parameters('demoPersonas'), 'true')), not(empty(parameters('webAppClientId'))))]");
  assert.equal(
    v.demoPresenterSettings,
    "[if(and(variables('demoPersonasOn'), not(empty(parameters('demoPresenterObjectId')))), createObject('Product__WebApp__DemoPresenterObjectId', parameters('demoPresenterObjectId'), 'Product__WebApp__DemoPresenterFrom', parameters('demoPresenterFrom'), 'Product__WebApp__DemoPresenterNoticesPerDay', parameters('demoPresenterNoticesPerDay')), createObject())]",
  );
  const site = ofType(settings.properties.template, 'Microsoft.Web/sites/config')[0];
  assert.match(site.properties, /variables\('demoPresenterSettings'\)/, 'the presenter settings are part of the app settings');
});

test('main.parameters.json maps the demo presenter settings, empty unless set', () => {
  const params = JSON.parse(fs.readFileSync(path.join(INFRA, 'main.parameters.json'), 'utf8')).parameters;
  assert.equal(params.demoPresenterObjectId?.value, '${PRODUCT_DEMO_PRESENTER_OBJECT_ID=}');
  assert.equal(params.demoPresenterFrom?.value, '${PRODUCT_DEMO_PRESENTER_FROM=}');
  assert.equal(params.demoPresenterNoticesPerDay?.value, '${PRODUCT_DEMO_PRESENTER_NOTICES_PER_DAY=3}');
});

test('main.parameters.json maps PRODUCT_CUSTOM_HOST_NAME', () => {
  const params = JSON.parse(fs.readFileSync(path.join(INFRA, 'main.parameters.json'), 'utf8')).parameters;
  assert.equal(params.customHostName?.value, '${PRODUCT_CUSTOM_HOST_NAME=}');
  assert.equal(params.customBaseUrl?.value, '${PRODUCT_CUSTOM_BASE_URL=}');
});

// Demo idle cost (2026-12-11): the database pauses after 15 idle minutes by default, the free offer is a switch that is
// off by default and bills the overage when on, and the work signals live in a container of the app's own storage.
test('the database pauses after 15 idle minutes, and the free offer is off by default and bills the overage', { skip }, () => {
  const p = template.parameters;
  assert.equal(p.sqlAutoPauseDelayMinutes?.defaultValue, 15);
  assert.equal(p.sqlFreeOffer?.type, 'string');
  assert.equal(p.sqlFreeOffer.defaultValue, 'false');
  assert.deepEqual(p.sqlFreeOffer.allowedValues, ['true', 'false']);
  const sql = deployment(template, 'sql');
  assert.ok(sql, 'the sql deployment is in the template');
  assert.equal(sql.properties.parameters.useFreeLimit.value, "[equals(parameters('sqlFreeOffer'), 'true')]");
  const inner = sql.properties.template;
  const v = inner.variables;
  assert.equal(p.sqlFreeOfferWhenUsedUp?.defaultValue, 'BillOverUsage');
  assert.deepEqual(p.sqlFreeOfferWhenUsedUp.allowedValues, ['BillOverUsage', 'AutoPause']);
  assert.equal(sql.properties.parameters.freeLimitExhaustionBehavior.value, "[parameters('sqlFreeOfferWhenUsedUp')]");
  assert.match(v.freeOfferProperties, /^\[if\(parameters\('useFreeLimit'\), union\(createObject\('useFreeLimit', true\(\), 'freeLimitExhaustionBehavior', parameters\('freeLimitExhaustionBehavior'\)\)/);
  assert.match(v.freeOfferProperties, /if\(equals\(parameters\('freeLimitExhaustionBehavior'\), 'AutoPause'\), createObject\('requestedBackupStorageRedundancy', 'Local'\), createObject\(\)\)/, 'AutoPause keeps local backups only');
  assert.equal(v.baseDatabaseProperties.autoPauseDelay, undefined, 'a free database sends no pause delay');
  assert.equal(v.pauseProperties, "[if(parameters('useFreeLimit'), createObject(), createObject('autoPauseDelay', parameters('autoPauseDelayMinutes')))]");
  assert.match(v.checkedMaxSizeGB, /fail\('The Azure SQL Database free offer holds at most 32 GB/);
  const db = ofType(inner, 'Microsoft.Sql/servers/databases').find(d => !String(d.name).includes('master') && d.existing !== true);
  assert.ok(db, 'the database is in the sql template');
  assert.equal(db.apiVersion, '2023-08-01', 'the API version that carries useFreeLimit and freeLimitExhaustionBehavior');
  assert.equal(db.properties, "[union(variables('baseDatabaseProperties'), variables('pauseProperties'), variables('freeOfferProperties'))]");
});

test('the work signals are on by default, in their own container of the app\'s storage account', { skip }, () => {
  const p = template.parameters;
  assert.equal(p.workSignal?.defaultValue, 'Blob');
  assert.deepEqual(p.workSignal.allowedValues, ['Blob', 'None']);
  const storage = deployment(template, 'storage');
  const containers = ofType(storage.properties.template, 'Microsoft.Storage/storageAccounts/blobServices/containers');
  assert.equal(containers.length, 2, 'the deployment package and the work signals');
  const settings = deployment(template, 'function-app-settings');
  assert.equal(settings.properties.parameters.workSignal.value, "[parameters('workSignal')]");
  assert.match(settings.properties.parameters.storageBlobEndpoint.value, /'storage'\).*\.outputs\.blobEndpoint\.value/);
  assert.match(settings.properties.parameters.workSignalContainerName.value, /'storage'\).*\.outputs\.workSignalContainerName\.value/);
  const v = settings.properties.template.variables;
  assert.equal(
    v.workSignalSettings,
    "[if(and(equals(parameters('workSignal'), 'Blob'), not(empty(parameters('storageBlobEndpoint')))), createObject('Product__WorkSignal__Mode', 'Blob', 'Product__WorkSignal__BlobServiceUri', parameters('storageBlobEndpoint'), 'Product__WorkSignal__Container', parameters('workSignalContainerName')), createObject('Product__WorkSignal__Mode', 'None'))]",
  );
  const site = ofType(settings.properties.template, 'Microsoft.Web/sites/config')[0];
  assert.match(site.properties, /variables\('workSignalSettings'\)/, 'the work signal settings are part of the app settings');
});

test('main.parameters.json maps the pause delay, the free offer and the work signals', () => {
  const params = JSON.parse(fs.readFileSync(path.join(INFRA, 'main.parameters.json'), 'utf8')).parameters;
  assert.equal(params.sqlAutoPauseDelayMinutes?.value, 15);
  assert.equal(params.sqlFreeOffer?.value, '${SQL_FREE_OFFER=false}');
  assert.equal(params.sqlFreeOfferWhenUsedUp?.value, '${SQL_FREE_OFFER_WHEN_USED_UP=BillOverUsage}');
  assert.equal(params.workSignal?.value, '${PRODUCT_WORK_SIGNAL=Blob}');
});
