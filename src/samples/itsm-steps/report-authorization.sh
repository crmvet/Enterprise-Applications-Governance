#!/usr/bin/env bash
# The change tool's step for a change in linked change mode: reports what the change tool says about one change
# (authorized, not authorized or canceled) to the product's record endpoint, POST /api/change-authorizations
# (mcp/contracts/record-endpoint.json, operation record-change-authorization). A sample to copy, never a service.
#
# - Fails soft: it always exits 0. On any error it writes one warning line to stderr and the change tool goes on.
# - Retries with the same idempotency key and the same body, only where a retry may help: 429 (honoring Retry-After),
#   502, 503 upstream_unavailable, 504 and transport faults. Never 400, 401, 403, 404, 409, 422 or
#   configuration_unavailable.
# - Sends no stored secret. The bearer token comes in ITSM_ACCESS_TOKEN, a short-lived token the change tool's own
#   federated sign-in obtained for this call. The script makes no token request, reads no client secret, never prints
#   the token, and keeps it out of the process list (curl reads the header from a file only this user can read).
# - Sends the token to one origin only: the one in ITSM_REPORT_URL, over https (plain http only to this machine), and
#   follows no redirect.
#
# Needs bash and curl 7.55 or later. No other tool.
#
# Settings (plain values, none is a secret):
#   ITSM_REPORT_URL         https://<product host>/api/change-authorizations (required)
#   ITSM_ACCESS_TOKEN       the short-lived bearer token (required)
#   ITSM_CHANGE_REQUEST_ID  the product's Change Request ID (required)
#   ITSM_STATE              authorized, not-authorized or cancelled; Authorized, Not authorized, Canceled also read (required)
#   ITSM_EVIDENCE_URL       the https link to the change in the change tool (required)
#   ITSM_CHANGE_NUMBER      the change tool's number, such as CHG0042 (required; it must be the change's own)
#   ITSM_REPORTED_ON        when the state held, UTC, such as 2026-11-27T08:50:00Z (default: now)
#   ITSM_NOTE               a short note kept with the fact
#   ITSM_IDEMPOTENCY_KEY    the retry key (default: itsm-<number or ID>-<state>-<reported on>); one per state change
#   ITSM_TIMEOUT_SECONDS    per call, 1 to 120 (default 20)
#   ITSM_MAX_ATTEMPTS       1 to 5 (default 3)

set -u

warn() {
  printf 'itsm-step: warning: %s The change tool goes on; the product records nothing for this report.\n' "$1" >&2
  exit 0
}

note() {
  printf 'itsm-step: %s\n' "$1"
}

json_escape() {
  local s="$1"
  s="${s//\\/\\\\}"
  s="${s//\"/\\\"}"
  s="${s//$'\t'/\\t}"
  s="${s//$'\n'/\\n}"
  s="${s//$'\r'/\\r}"
  printf '%s' "$s" | tr -d '\000-\010\013\014\016-\037'
}

setting() {
  local value="${!1:-}"
  value="${value#"${value%%[![:space:]]*}"}"
  value="${value%"${value##*[![:space:]]}"}"
  printf '%s' "$value"
}

command -v curl > /dev/null 2>&1 || warn "curl is not installed."

url="$(setting ITSM_REPORT_URL)"
token="${ITSM_ACCESS_TOKEN:-}"
change="$(setting ITSM_CHANGE_REQUEST_ID)"
state_in="$(setting ITSM_STATE)"
evidence="$(setting ITSM_EVIDENCE_URL)"
number="$(setting ITSM_CHANGE_NUMBER)"
reported="$(setting ITSM_REPORTED_ON)"
note_text="${ITSM_NOTE:-}"
key="$(setting ITSM_IDEMPOTENCY_KEY)"
timeout="$(setting ITSM_TIMEOUT_SECONDS)"
attempts="$(setting ITSM_MAX_ATTEMPTS)"

[ -n "$url" ] || warn "ITSM_REPORT_URL is not set."
[ -n "$token" ] || warn "ITSM_ACCESS_TOKEN is not set. The change tool's federated sign-in gives the step its token."
[ -n "$change" ] || warn "ITSM_CHANGE_REQUEST_ID is not set."
[ -n "$evidence" ] || warn "ITSM_EVIDENCE_URL is not set."
[ -n "$number" ] || warn "ITSM_CHANGE_NUMBER is not set. The report names the change's own number, or the product refuses it."

case "$(printf '%s' "$state_in" | tr '[:upper:]' '[:lower:]' | tr ' _' '--')" in
  authorized|approved) state="authorized" ;;
  not-authorized|rejected|declined) state="not-authorized" ;;
  cancelled|canceled) state="cancelled" ;;
  *) warn "ITSM_STATE is authorized, not-authorized or cancelled, not '${state_in}'." ;;
esac

# The one origin the token may go to: https, or plain http to this machine. No user name, no key in the URL.
if [[ ! "$url" =~ ^(https?)://([^/?#]+)(/[^?#]*)?(\?[^#]*)?$ ]]; then
  warn "ITSM_REPORT_URL is not an absolute http or https URL."
fi
scheme="${BASH_REMATCH[1]}"
authority="${BASH_REMATCH[2]}"
query="${BASH_REMATCH[4]:-}"
case "$authority" in
  *@*) warn "ITSM_REPORT_URL carries a user name. Put no credential in the URL." ;;
esac
host="${authority%:*}"
[[ "$authority" == \[*\]* ]] && host="${authority%%]*}]"
if [ "$scheme" = "http" ]; then
  case "$host" in
    127.0.0.1|localhost|"[::1]") protocols="=http" ;;
    *) warn "ITSM_REPORT_URL must be https. Plain http goes only to this machine." ;;
  esac
else
  protocols="=https"
fi
if [[ "$query" =~ [?\&](code|sig|key|token|access_token|api-key)= ]]; then
  warn "ITSM_REPORT_URL carries a key in its query. The step signs in with its token only."
fi
[[ "$evidence" =~ ^https:// ]] || warn "ITSM_EVIDENCE_URL must be an https link to the change in the change tool."

if [ -z "$reported" ]; then
  reported="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
fi
[[ "$reported" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]+)?Z$ ]] || warn "ITSM_REPORTED_ON is a UTC date and time, such as 2026-11-27T08:50:00Z."

if [ -z "$key" ]; then
  key="itsm-${number:-$change}-${state}-$(printf '%s' "$reported" | tr -d ':-')"
fi
[[ "$key" =~ ^[A-Za-z0-9._:-]{1,200}$ ]] || warn "ITSM_IDEMPOTENCY_KEY holds letters, digits, '.', '_', ':' and '-' only."

[[ "${timeout:-20}" =~ ^[0-9]+$ ]] && [ "${timeout:-20}" -ge 1 ] && [ "${timeout:-20}" -le 120 ] || warn "ITSM_TIMEOUT_SECONDS is 1 to 120."
[[ "${attempts:-3}" =~ ^[0-9]+$ ]] && [ "${attempts:-3}" -ge 1 ] && [ "${attempts:-3}" -le 5 ] || warn "ITSM_MAX_ATTEMPTS is 1 to 5."
timeout="${timeout:-20}"
attempts="${attempts:-3}"

body="{\"idempotencyKey\":\"$(json_escape "$key")\",\"changeRequestId\":\"$(json_escape "$change")\",\"state\":\"${state}\",\"evidenceUrl\":\"$(json_escape "$evidence")\""
[ -n "$number" ] && body="${body},\"externalChangeNumber\":\"$(json_escape "$number")\""
body="${body},\"reportedOn\":\"${reported}\""
[ -n "$note_text" ] && body="${body},\"note\":\"$(json_escape "$note_text")\""
body="${body}}"

work="$(umask 077 && mktemp -d)" || warn "No temporary folder."
trap 'rm -rf "$work"' EXIT
( umask 077 && printf 'Authorization: Bearer %s\n' "$token" > "$work/auth" )
unset token ITSM_ACCESS_TOKEN
printf '%s' "$body" > "$work/body"

attempt=1
while :; do
  status="$(curl --silent --show-error --proto "$protocols" --max-redirs 0 --max-time "$timeout" \
    --request POST --header @"$work/auth" --header "Content-Type: application/json" --header "Idempotency-Key: $key" \
    --data-binary @"$work/body" --dump-header "$work/headers" --output "$work/answer" --write-out '%{http_code}' "$url" 2> "$work/error")"
  code=$?
  answer="$(cat "$work/answer" 2> /dev/null || true)"
  retry_after=1
  retry=no
  if [ $code -ne 0 ] || [ -z "$status" ] || [ "$status" = "000" ]; then
    reason="the call did not reach the product ($(head -c 200 "$work/error" | tr -d '\r\n'))"
    retry=yes
  else
    case "$status" in
      201) note "recorded: the change tool's report on change ${change} is a new fact (${state})."; exit 0 ;;
      200) note "already recorded: this key was reported before, and nothing new was written."; exit 0 ;;
      3??)
        location="$(grep -i '^location:' "$work/headers" | head -n 1 | cut -d' ' -f2- | tr -d '\r')"
        warn "the product answered ${status} and points to '${location}'. The step follows no redirect: set ITSM_REPORT_URL to the endpoint's own URL." ;;
      429)
        reason="the product answered 429 rate_limited"
        retry=yes
        header_wait="$(grep -i '^retry-after:' "$work/headers" | head -n 1 | tr -dc '0-9')"
        [ -n "$header_wait" ] && retry_after="$header_wait"
        ;;
      503)
        if printf '%s' "$answer" | grep -q '"configuration_unavailable"'; then
          warn "the product answered 503 configuration_unavailable. An admin fixes the configuration first; the step does not retry."
        fi
        reason="the product answered 503"
        retry=yes
        ;;
      502|504)
        reason="the product's front end answered ${status}"
        retry=yes
        ;;
      *)
        error_code="$(printf '%s' "$answer" | grep -o '"code":"[a-z_]*"' | head -n 1 | cut -d'"' -f4)"
        warn "the product answered ${status} ${error_code:-with no error code}. A retry would not help." ;;
    esac
  fi

  if [ "$retry" != yes ] || [ "$attempt" -ge "$attempts" ]; then
    warn "${reason} after ${attempt} attempt(s)."
  fi
  [ "$retry_after" -gt 30 ] && retry_after=30
  sleep "$retry_after"
  attempt=$((attempt + 1))
done
