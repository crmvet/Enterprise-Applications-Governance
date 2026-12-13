// The page MSAL's silent token renewal loads in a hidden frame (blank.html, the web app's second redirect URI). It only
// hands the sign-in response back to the page that asked (MSAL 5's redirect bridge) and shows nothing. The host lets
// this page alone be framed, and only by the web app's own origin (ProductWebApp.SilentSignInPage); the web app's page
// itself is framed by no one, which is why renewing in a frame of it failed.
import { broadcastResponseToMainFrame } from '@azure/msal-browser/redirect-bridge';

void broadcastResponseToMainFrame().catch(() => {
  // Nothing to show in a hidden frame: the page that asked times out and signs in again with a full-page redirect.
});
