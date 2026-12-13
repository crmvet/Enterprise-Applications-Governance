// The silent token request of the web app's Entra sign-in (msalAuth.ts). MSAL tries the cached token and the refresh
// token first; when it must renew in a hidden frame, it loads the redirect URI of the request. That is the silent
// sign-in page (blank.html, which the host lets the web app frame), never the web app's own page, which no one may frame.
import type { AccountInfo } from '@azure/msal-browser';

export function silentRequest(scopes: string[], account: AccountInfo, silentRedirectUri?: string) {
  return silentRedirectUri ? { scopes, account, redirectUri: silentRedirectUri } : { scopes, account };
}
