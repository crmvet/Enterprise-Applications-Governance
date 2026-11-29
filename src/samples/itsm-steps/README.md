# Change tool step samples

Copy-paste samples for a portfolio in linked change mode, where the organization's own change tool authorizes changes
and the product runs no approval of its own (document 23, P03 linked mode). When the change tool authorizes a change,
does not authorize it, or cancels it, a step in the change tool reports that state to the product. The product keeps
it as an authorization fact on the change, and the change reads "Authorized: reported by the change tool". No
workflow runs in the product: a deployment record that arrives later takes its missing-approval flag from the fact.
A recorded change number alone never counts.

Each sample calls the record endpoint, `POST /api/change-authorizations`, with the contract in
`mcp/contracts/record-endpoint.json` (operation `record-change-authorization`) and
`mcp/contracts/record-endpoint/change-authorization.request.schema.json`. The change tool's step does not use MCP: no
model chooses tools there, so the step calls one plain HTTPS endpoint.

These samples are generic. They are not a ServiceNow business rule, a Jira automation or any other vendor's outbound
step: each change tool calls out in its own way, and that needs the vendor's own instance to build and test. Wire the
sample, or its one HTTPS call, into the change tool's own outbound step.

## Files

| Path | What |
|---|---|
| `report-authorization.sh` | The bash sample. Needs bash and curl 7.55 or later, no other tool |
| `report-authorization.ps1` | The PowerShell sample. Written for Windows PowerShell 5.1 and PowerShell 7; the local test runs it with `pwsh` when it is there, else Windows PowerShell |
| `test/itsm-steps.test.mjs` | The local test: runs each sample against the record endpoint stub of `../pipeline-steps/stub/server.mjs` |

## The rules both samples keep

**Fails soft.** A failed report never fails the change tool's own work. The script always exits 0 and writes one
warning line; the product then has no fact for this report, and a person can attest on the change page instead.

**Idempotent.** Every body carries `idempotencyKey`. The key is the same for every retry of one state change, and
different for the next state change of the same change. Set `ITSM_IDEMPOTENCY_KEY` to the change tool's own ID of
that state change where it has one. The default is `itsm-<change number or ID>-<state>-<reported on>`, which is stable
when `ITSM_REPORTED_ON` comes from the change tool. A retry sends the same bytes with the same key, and the endpoint
answers 200 with `created: false`. The same key with a different body from the same step is refused (409), which
shows a key that is not unique enough. Keys are per caller: a key someone else used first, such as an AI client that
guessed the default key, never blocks the step's report and never hands the step anything of theirs (the engine
records the step's report under its own form of the key). The script retries only where a retry may help: 429 (honoring `Retry-After`, at most 30 seconds),
502, 503 `upstream_unavailable`, 504 and transport faults. It never retries `configuration_unavailable`: an admin must
fix the configuration first.

**No stored secret.** The bearer token comes in `ITSM_ACCESS_TOKEN`: a short-lived token the change tool's own
federated sign-in (workload identity federation, or a managed identity) obtained for the product's API, just before
the call. The script makes no token request, reads no client secret, a certificate or a key, and never prints the
token. The bash sample keeps the token out of the process list: curl reads the header from a file only this user can
read, removed when the script ends.

**The token goes only to the record endpoint.** The script sends the token to the URL in `ITSM_REPORT_URL` only, over
https; the one exception is plain http to this machine (`127.0.0.1`, `localhost`, `[::1]`) for the local stub. It
refuses a URL with a user name or a key in its query, and follows no redirect: a 3xx answer is a warning that names
where it pointed, and nothing is sent there.

WORKING DEFAULT (open design question 12). The change tool's step holds the authorization reporter role directly: the
`ChangeAuthorization.Record` app role assigned to its service principal, and a Workload Grant (C42) for the
`authorization-reporter` role that a platform admin records with a reason, the deciding decision and an expiry. The
app role lets the token through the door; the Workload Grant is what the engine checks. People attest on the change
page instead, and agent identities never get a grant.

## Settings

All are plain settings, none is a secret but the short-lived token.

| Variable | Body field or use |
|---|---|
| `ITSM_REPORT_URL` | `https://<product host>/api/change-authorizations` (required) |
| `ITSM_ACCESS_TOKEN` | The short-lived bearer token (required). Sent only to `ITSM_REPORT_URL`, never printed |
| `ITSM_CHANGE_REQUEST_ID` | `changeRequestId`: the product's Change Request ID (required) |
| `ITSM_STATE` | `state`: `authorized`, `not-authorized` or `cancelled` (required). `Authorized`, `Approved`, `Not authorized`, `Rejected`, `Declined` and `Canceled` are read too |
| `ITSM_EVIDENCE_URL` | `evidenceUrl`: the https link to the change in the change tool (required). A fact counts only with an https link |
| `ITSM_CHANGE_NUMBER` | `externalChangeNumber`: the change tool's number (required). It must be the change's own, or the endpoint refuses the report (422); without it the step sends nothing, as the endpoint would refuse it (400) |
| `ITSM_REPORTED_ON` | `reportedOn`: when the state held, UTC (default: now). More than five minutes after the product's clock is refused (400) |
| `ITSM_NOTE` | `note`: a short note kept with the fact, such as who authorized the change |
| `ITSM_IDEMPOTENCY_KEY` | `idempotencyKey` (default as above) |
| `ITSM_TIMEOUT_SECONDS`, `ITSM_MAX_ATTEMPTS` | Per call 1 to 120 s (default 20); 1 to 5 attempts (default 3) |

## The answers

| Status | Meaning | The script |
|---|---|---|
| 201 | A new fact was written | Writes "recorded" |
| 200 | A retry matched the key, or `validateOnly` was true; nothing new was written | Writes "already recorded" |
| 400 | The body breaks the contract, or `reportedOn` is in the future | Warns, no retry |
| 401, 403 | No valid app-only token, no `ChangeAuthorization.Record` app role, or no current Workload Grant | Warns, no retry |
| 404 | `changeRequestId` names no change | Warns, no retry |
| 409 | This step used the key before with another body | Warns, no retry |
| 422 | The change is not in linked mode, or the number is not the change's own | Warns, no retry |
| 429, 502, 503, 504 | Busy or briefly down (but not `configuration_unavailable`) | Retries with the same key |

## Run the local test

No sign-in, no tenant, no network beyond 127.0.0.1. From `src/`, after `npm ci` in `src/tools` (the stub uses the
pinned ajv there; no new package):

```
node samples/itsm-steps/test/itsm-steps.test.mjs
```

The test runs the bash sample when bash and curl are on the machine, and the PowerShell sample when `pwsh` (or Windows
PowerShell on Windows) is. A sample it cannot run is reported as skipped, never as passed. `node tools/ci.mjs` runs
this test in its `samples` check, after the pipeline step samples' test. To try a sample by hand,
start the stub and point the script at it:

```
node samples/pipeline-steps/stub/server.mjs --port 7071
ITSM_REPORT_URL=http://127.0.0.1:7071/api/change-authorizations ITSM_ACCESS_TOKEN=stub-access-token-not-real \
  ITSM_CHANGE_REQUEST_ID=d0000000-0000-4000-8000-000000000007 ITSM_STATE=authorized \
  ITSM_EVIDENCE_URL=https://itsm.example.org/change/CHG0042 ITSM_CHANGE_NUMBER=CHG0042 \
  bash samples/itsm-steps/report-authorization.sh
```

The stub runs no engine and looks up no change: its answers are fixed values, validated against the response schema,
so a contract change that the stub does not follow fails the test. The Azure host's own tests
(`adapters/azure/tests/Product.Azure.Tests/RecordEndpointTests.cs`) run the same route against the engine.

## What is verified and what is not

Verified locally: the body against the contract schema, the default key, retries with the same key and bytes after
503 and 429, a re-run answered 200, every refusal failing soft without a retry, no endpoint, settings the script
cannot use, that no secret in the environment reaches the wire and the token is never printed, and that a redirect
is not followed. The test ran the bash sample on Linux and on Windows (Git Bash), and the PowerShell sample on
Windows PowerShell 5.1 on the author's machine. The test takes `pwsh` (PowerShell 7) first, so the repository's CI on
Windows runs the sample with it when the runner has it, and a machine with neither PowerShell skips that sample.

Not verified: a real change tool's outbound call, its federated sign-in against Microsoft Entra ID, and the
`ChangeAuthorization.Record` app role on a real app registration. Each needs a tenant or a vendor's instance.
