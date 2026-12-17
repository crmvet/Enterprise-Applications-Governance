// The web app's tool client: the same ToolClient the pages use in the harness, over the product's REST API.
//
//   POST <apiBase>/<tool>   one tool, the JSON body is the tool's input. The body of every answer is the tool's
//                           envelope, on every status (200, 400, 401, 403, 404, 409, 422, 429, 5xx). The reads, and on
//                           the web app's own person entry the writes too (D-36): the engine checks a person's write
//                           exactly as it checks an AI client's, and a refused write writes nothing. answer_approval is
//                           served only here, to a person (D-38).
//   GET  <apiBase>/me       the signed-in caller: object ID, product roles and the group that grants each, the name, the
//                           actor kind, and in a demo install the demo persona the request ran as (D-39).
//   GET  <apiBase>/info     the service: engine version, MCP endpoint and protocol, configuration in force.
//
// Rules:
// - Headers from the sign-in (the bearer token, or the development persona) go only to apiBase. No cookies are sent.
// - The extra headers (the demo persona switch, X-Product-Demo-Persona) go only to apiBase too, and never replace a
//   sign-in header.
// - Every call carries the person's calendar day in the display zone (X-Product-Local-Day, B24-21), so a date-only
//   value the server stamps by default (a review done today, a document checked today) is the person's day, not the
//   UTC day. The server keeps it only within a day of its own UTC day.
// - 401 starts sign-in again (AuthSession.onUnauthorized) and still answers the panel with the envelope; a 401 that is
//   step_up_required does not: the action sheet offers the fresh sign-in (AuthSession.stepUp).
// - A timeout, a network fault or an answer that is not an envelope becomes a failure envelope, so the panel shows it
//   like any other failure and the rest of the page keeps working. Nothing here throws to a page.
// - A read whose connection broke is asked once more, after a moment: a page reads many things again after a write, and
//   one dropped connection on whoami used to read as "no rights", which took an open sheet away with the engine's answer
//   in it. A write is never sent again by itself: nobody knows whether the first one arrived.
import { SignInUnavailable, type AuthSession } from '../auth/types';
import { WRITE_TOOLS, type Envelope, type ErrorCode, type Failure, type IsoDateTime, type ToolData, type ToolName } from './contracts';
import type { ToolClient } from './toolClient';
import { todayInZone } from './format';

export const LOCAL_DAY_HEADER = 'X-Product-Local-Day';

export interface MeRole {
  roleKey: string;
  label: string;
  viaGroup: { objectId: string; displayLabel: string } | null;
}

// The demo persona a request ran as (D-39): only in a demo install, when the page sent X-Product-Demo-Persona.
export interface DemoPersonaUse {
  name: string;
  label: string;
}

export interface Me {
  objectId: string;
  name: string | null;
  // "person" through the web app's own entry; "ai-client-for-person" before the host has it.
  actorKind: string | null;
  roles: MeRole[];
  // Null when no demo persona is in use. When set, every other field is the persona's.
  demoPersona: DemoPersonaUse | null;
  configurationSetKey: string | null;
  configurationSetVersion: number | null;
  asOf: IsoDateTime | null;
  correlationId: string | null;
}

export interface ServiceInfo {
  serverName: string | null;
  engineVersion: string | null;
  mcpEndpoint: string | null;
  mcpProtocolVersion: string | null;
  configuration: { configurationSetKey: string; versionNumber: number } | null;
  asOf: IsoDateTime | null;
}

export type Answer<T> = { ok: true; value: T } | { ok: false; failure: Failure };

export interface ApiClient extends ToolClient {
  me(): Promise<Answer<Me>>;
  info(): Promise<Answer<ServiceInfo>>;
}

export interface ApiClientOptions {
  // An absolute URL with no trailing slash, from a validated config.json.
  apiBase: string;
  auth: Pick<AuthSession, 'headers' | 'onUnauthorized'>;
  fetch: typeof fetch;
  timeoutMs?: number;
  // Headers for every call to apiBase beside the sign-in's, such as the demo persona. Read on each call.
  extraHeaders?: () => Record<string, string>;
}

export const CORRELATION_HEADER = 'X-Correlation-Id';
const CLIENT_SIDE = 'client-side';
const NOT_REACHED = 'The product could not be reached. Check the connection and try again.';
const RETRY_AFTER_MS = 300;
const TOOL = /^[a-z][a-z0-9_]{0,63}$/;

const STATUS_CODES: Record<number, ErrorCode> = {
  400: 'validation',
  401: 'not_signed_in',
  403: 'not_authorized',
  404: 'not_found',
  409: 'conflict',
  422: 'rule_violation',
  429: 'rate_limited',
};

const STATUS_TEXT: Partial<Record<ErrorCode, string>> = {
  validation: 'The product could not read this request.',
  not_signed_in: 'Sign in to see this section.',
  not_authorized: 'You cannot see this section.',
  not_found: 'The product does not serve this request.',
  conflict: 'The record changed. Reload the page.',
  rule_violation: 'A rule refused this request.',
  rate_limited: 'Too many requests. Wait a minute and try again.',
};

export function failureOf(code: ErrorCode, message: string, correlationId = CLIENT_SIDE, retryAfterSeconds?: number): Failure {
  return {
    ok: false,
    summary: message,
    error: retryAfterSeconds === undefined ? { code, message } : { code, message, retryAfterSeconds },
    correlationId,
  };
}

const isObject = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null && !Array.isArray(v);
const str = (v: unknown): string | null => (typeof v === 'string' ? v : null);
const num = (v: unknown): number | null => (typeof v === 'number' && Number.isFinite(v) ? v : null);

// The envelope shape of envelope.schema.json, checked loosely: the pages read the rest by contract.
export function isEnvelope(value: unknown): value is Envelope<unknown> {
  if (!isObject(value) || typeof value.ok !== 'boolean' || typeof value.correlationId !== 'string') return false;
  return value.ok ? 'data' in value : isObject(value.error) && typeof value.error.code === 'string' && typeof value.error.message === 'string';
}

interface Raw {
  status: number;
  body: unknown;
  correlationId: string;
  retryAfter?: number;
}

function retryAfterOf(response: Response): number | undefined {
  const value = Number(response.headers.get('Retry-After'));
  return Number.isInteger(value) && value >= 0 ? value : undefined;
}

// A failure for an answer whose body is not an envelope (a proxy page, an empty body).
function statusFailure(raw: Raw): Failure {
  const code = STATUS_CODES[raw.status] ?? 'upstream_unavailable';
  const message = STATUS_TEXT[code] ?? `The product could not answer (HTTP ${raw.status}). Try again in a minute.`;
  return failureOf(code, message, raw.correlationId, raw.retryAfter);
}

export function createApiClient(options: ApiClientOptions): ApiClient {
  const timeoutMs = options.timeoutMs ?? 30_000;
  const base = options.apiBase.replace(/\/+$/, '');

  async function send(method: 'GET' | 'POST', path: string, body?: unknown): Promise<Raw | Failure> {
    let auth: Record<string, string>;
    try {
      auth = await options.auth.headers();
    } catch (e) {
      if (e instanceof SignInUnavailable) return failureOf('upstream_unavailable', e.message);
      return failureOf('not_signed_in', e instanceof Error && e.message ? e.message : STATUS_TEXT.not_signed_in!);
    }

    const controller = new AbortController();
    let timedOut = false;
    const timer = setTimeout(() => {
      timedOut = true;
      controller.abort();
    }, timeoutMs);
    try {
      const headers: Record<string, string> = { Accept: 'application/json', [LOCAL_DAY_HEADER]: todayInZone(), ...(options.extraHeaders?.() ?? {}), ...auth };
      if (body !== undefined) headers['Content-Type'] = 'application/json';
      const response = await options.fetch(`${base}/${path}`, {
        method,
        headers,
        body: body === undefined ? undefined : JSON.stringify(body),
        signal: controller.signal,
        credentials: 'omit',
        cache: 'no-store',
        redirect: 'error',
      });
      const text = await response.text();
      let parsed: unknown = null;
      if (text) {
        try {
          parsed = JSON.parse(text);
        } catch {
          parsed = null;
        }
      }
      const raw: Raw = {
        status: response.status,
        body: parsed,
        correlationId: response.headers.get(CORRELATION_HEADER) ?? (isObject(parsed) ? str(parsed.correlationId) : null) ?? CLIENT_SIDE,
        retryAfter: retryAfterOf(response),
      };
      // A step-up refusal (D-38) is not a lost sign-in: the page offers a fresh sign-in itself, so the person keeps what
      // they typed until they choose to go.
      const stepUp = isObject(parsed) && isObject(parsed.error) && parsed.error.code === 'step_up_required';
      if (response.status === 401 && !stepUp) options.auth.onUnauthorized();
      return raw;
    } catch {
      return timedOut
        ? failureOf('upstream_unavailable', `The product did not answer within ${Math.round(timeoutMs / 1000)} seconds. Try again in a minute.`)
        : failureOf('upstream_unavailable', NOT_REACHED);
    } finally {
      clearTimeout(timer);
    }
  }

  const isFailure = (r: Raw | Failure): r is Failure => 'ok' in r && r.ok === false;

  // A read, asked once more when its connection broke (not on a timeout, a refusal or any answer of the product).
  async function sendRead(method: 'GET' | 'POST', path: string, body?: unknown): Promise<Raw | Failure> {
    const first = await send(method, path, body);
    if (!isFailure(first) || first.error.message !== NOT_REACHED) return first;
    await new Promise(resolve => setTimeout(resolve, RETRY_AFTER_MS));
    return send(method, path, body);
  }

  async function read<T>(path: string, parse: (body: Record<string, unknown>) => T | null): Promise<Answer<T>> {
    const r = await sendRead('GET', path);
    if (isFailure(r)) return { ok: false, failure: r };
    if (r.status === 200 && isObject(r.body)) {
      const value = parse(r.body);
      if (value !== null) return { ok: true, value };
    }
    if (isEnvelope(r.body) && !r.body.ok) return { ok: false, failure: r.body };
    return { ok: false, failure: statusFailure(r) };
  }

  return {
    async call<N extends ToolName>(tool: N, input: Record<string, unknown>): Promise<Envelope<ToolData[N]>> {
      if (!TOOL.test(tool)) return failureOf('validation', 'The page asked for a tool name the product does not use.');
      const isWrite = (WRITE_TOOLS as readonly string[]).includes(tool);
      const r = await (isWrite ? send : sendRead)('POST', encodeURIComponent(tool), input);
      if (isFailure(r)) return r;
      if (isEnvelope(r.body)) return r.body as Envelope<ToolData[N]>;
      return statusFailure(r);
    },

    me: () => read<Me>('me', body => {
      const objectId = str(body.objectId);
      if (!objectId) return null;
      const roles: MeRole[] = Array.isArray(body.roles)
        ? body.roles.filter(isObject).map(r => ({
          roleKey: str(r.roleKey) ?? '',
          label: str(r.label) ?? str(r.roleKey) ?? '',
          viaGroup: isObject(r.viaGroup) && str(r.viaGroup.objectId)
            ? { objectId: str(r.viaGroup.objectId)!, displayLabel: str(r.viaGroup.displayLabel) ?? '' }
            : null,
        })).filter(r => r.roleKey)
        : [];
      return {
        objectId,
        name: str(body.name),
        actorKind: str(body.actorKind),
        roles,
        demoPersona: isObject(body.demoPersona) && str(body.demoPersona.name)
          ? { name: str(body.demoPersona.name)!, label: str(body.demoPersona.label) ?? str(body.demoPersona.name)! }
          : null,
        configurationSetKey: str(body.configurationSetKey),
        configurationSetVersion: num(body.configurationSetVersion),
        asOf: str(body.asOf),
        correlationId: str(body.correlationId),
      };
    }),

    info: () => read<ServiceInfo>('info', body => {
      const c = isObject(body.configuration) ? body.configuration : null;
      return {
        serverName: str(body.serverName),
        engineVersion: str(body.engineVersion),
        mcpEndpoint: str(body.mcpEndpoint),
        mcpProtocolVersion: str(body.mcpProtocolVersion),
        configuration: c && str(c.configurationSetKey) && num(c.versionNumber) !== null
          ? { configurationSetKey: str(c.configurationSetKey)!, versionNumber: num(c.versionNumber)! }
          : null,
        asOf: str(body.asOf),
      };
    }),
  };
}
