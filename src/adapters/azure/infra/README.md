# infra: the Azure template

This folder and `../azure.yaml` are an Azure Developer CLI (azd) template. It is designed to deploy the product into the
client's own Azure subscription: one Azure Functions app that hosts the API, the MCP server, the engine and the
product's web app (under `/app`, on the same origin as the API), over Azure SQL Database, behind Microsoft Entra ID
sign-in.

Early work, not a release: the template compiles (`az bicep build`, no sign-in) and has been provisioned as a demo
install with fictional data and the persona switch on. A real install cannot reach its first configuration version
yet, and the Claude Code client, the pipelines, the approval runner and the live directory reads have not been set up
against a real tenant. `../STATUS.md` lists what is still to check.

This README is the template's reference: every resource, parameter and app setting. The install path in order, with
the checks after deploy and a demo install, is [`../../../docs/install.md`](../../../docs/install.md).

The client's administrator deploys it with `azd up`, signed in as themselves (`azd auth login`). Nothing in the
template signs in for them, and no step uses a password, a client secret or a storage key.

## What gets deployed

Everything goes into one resource group, `rg-<environment name>` by default. Names end with a short token derived
from the subscription, the environment name and the region, shown here as `<token>`.

| Resource | Name | What it is for | Security settings |
|---|---|---|---|
| Function app | `func-<token>` | The service: `/mcp`, `/api/...`, the web app under `/app`, the record endpoint, the approval outcome endpoint and the approval runner's routes, health, the protected resource metadata. Linux, .NET 10 isolated worker, one catch-all HTTP function | System-assigned managed identity. HTTPS only, TLS 1.2 minimum, FTP off, publishing passwords off (azd deploys with your Microsoft Entra sign-in) |
| User-assigned managed identity | `id-directory-<token>` | Only when the directory reads are `Live`: the API app registration trusts it through a federated identity credential for the on-behalf-of exchange | No Azure role. The function app carries it next to its system-assigned identity |
| Flex Consumption plan | `plan-<token>` | Hosting plan (FC1). Scales out on demand and to zero when idle | |
| Storage account | `st<token>` | The Functions host's storage, the `deployment-package` container that holds the code package, and the `work-signals` container of the approval runner's work signals (one small blob per outbox; see "Idle cost" below) | Shared key access off, public blob access off, TLS 1.2 minimum. The app reaches it with its managed identity |
| Azure SQL logical server | `sql-<token>` | The product's data | Microsoft Entra-only authentication (no SQL logins), TLS 1.2 minimum, security audit events to Log Analytics |
| Azure SQL database | `product` | Serverless General Purpose database (1 vCore maximum, pauses after 15 idle minutes by default; on the free offer when `SQL_FREE_OFFER` is `true`) | The app connects as its managed identity, a contained database user the post-provision hook creates |
| Log Analytics workspace | `log-<token>` | Logs, Application Insights data and SQL audit events | Resource-permission log access |
| Application Insights | `appi-<token>` | Telemetry from the Functions host and the worker (OpenTelemetry) | Key based ingestion off by default: only the app's identity can send telemetry |
| Key Vault | `kv-<token>` | The telemetry salt. Only deployed when you give a salt | Azure RBAC, soft delete. The app reads the secret through a Key Vault reference |

Role assignments for the app's managed identity, each on one resource only (Microsoft names the storage and Application
Insights roles in
[Configure connections to remote services in Azure Functions](https://learn.microsoft.com/azure/azure-functions/manage-connections#grant-permissions-to-an-identity)):

| Role | On | Why |
|---|---|---|
| Storage Blob Data Owner | The storage account | Host storage and the deployment package |
| Storage Table Data Contributor | The storage account | The Functions host's diagnostic events |
| Monitoring Metrics Publisher | Application Insights | Telemetry with Microsoft Entra authentication |
| Key Vault Secrets User | The Key Vault, when there is one | The telemetry salt reference |

App settings hold no secrets: the SQL connection string uses `Authentication=Active Directory Managed Identity`, host
storage uses `AzureWebJobsStorage__accountName` with the managed identity, and the telemetry salt is a Key Vault
reference. The template writes the full set of app settings on every provision, so add any new setting to
`modules/function-app-settings.bicep`, not in the portal.

The post-provision hook (`hooks/postprovision.ps1` on Windows, `hooks/postprovision.sh` elsewhere) runs the product's
SQL migrations as the person who ran azd: the tables, the row-level security policies, and the app's managed identity
as a contained database user with its grants. The app's own identity never changes the schema. The hook runs the local
server's `migrate` command (`../Product.Azure.Server`) with two configuration values: `ConnectionStrings__Product`, a
connection string with `Authentication=Active Directory Default` (the azd sign-in), and
`Product__Migrate__AppIdentityName`, the function app's name, which is the display name of its managed identity and so
the database user name.

| File | What it holds |
|---|---|
| `main.bicep` | Subscription-scope entry point: the resource group, the modules, the outputs azd stores |
| `main.parameters.json` | How azd environment values map to the Bicep parameters |
| `modules/function-app.bicep` | The plan, the function app and its identities |
| `modules/directory-identity.bicep` | The directory reads' user-assigned managed identity |
| `modules/function-app-settings.bicep` | Every app setting |
| `modules/storage.bicep` | The storage account and the deployment container |
| `modules/sql.bicep` | The logical server, the database, firewall rules, auditing |
| `modules/monitoring.bicep` | Log Analytics and Application Insights |
| `modules/keyvault.bicep` | The Key Vault and the telemetry salt secret |
| `modules/role-assignments.bicep` | The app identity's role assignments |
| `hooks/` | The post-provision migration (`azure.yaml` runs it again as the post-deploy hook), and the pre-package build of the web app (`build-web-app.ps1`, `build-web-app.sh`: `npm ci --ignore-scripts` and `npm run build:app` in `src/ui/harness`; the Functions project then carries `dist/app` as `wwwroot/app`) |

## Before you deploy: the Microsoft Entra app registrations

The template does not create Microsoft Entra objects. The client's administrator creates them by hand in the Microsoft
Entra admin center, once per tenant, and passes the client IDs to azd. Four kinds are needed; the last two are needed
only for the features they serve.

### 1. The API app registration

This is the app the service validates tokens for. Its client ID is the token audience.

1. **App registrations > New registration.** Any name, for example "Enterprise Applications Governance API".
   Supported account types: accounts in this organizational directory only. No redirect URI.
2. **Manifest.** Set `api.requestedAccessTokenVersion` to `2`. The service accepts v2 access tokens only.
3. **Expose an API.** Set the Application ID URI to the MCP endpoint's canonical URL, `https://<your host>/mcp`,
   with no trailing slash. Microsoft Entra accepts an `https` Application ID URI only on a verified custom domain or
   the initial domain of your tenant
   ([Restrictions on identifier URIs](https://learn.microsoft.com/entra/identity-platform/identifier-uri-restrictions)),
   so this needs the custom domain described in [Custom domain](#custom-domain-and-the-application-id-uri).
   Until the domain is bound, keep the default `api://<client id>`: health, metadata, the REST routes and the pipeline
   routes work, but MCP clients such as Claude Code need the canonical URL to get a token.
4. **Expose an API > Add a scope**, twice:
   - `mcp.access`: who can consent "Admins only", display name "Use the governance MCP server". MCP clients request it.
   - `api.access`: who can consent "Admins only", display name "Use the governance web app". The product's web app
     requests it.
5. **App roles > Create app role** for people. One per product role, allowed member types "Users/Groups", with the
   role key from the configuration as the value: `requester`, `maker`, `application-owner`, `data-owner`,
   `architect`, `change-manager`, `change-board`, `pmo`, `ai-lead`, `security-reviewer`, `platform-admin`,
   `data-governance-lead`, `configuration-admin`, `auditor`, `reader`.
6. **App roles > Create app role** for workloads, allowed member types "Applications":
   - `Deployment.Record`: pipelines that record deployments (`POST /api/deployments`).
   - `Approval.Write`: the approval runner that writes approval outcomes.
   - `ChangeAuthorization.Record`: the change tool's step of a portfolio in linked change mode, which reports a
     change's authorization (`POST /api/change-authorizations`; `../../../samples/itsm-steps`). Only when a portfolio
     keeps its own change tool.
7. **Token configuration > Add groups claim.** Choose "Groups assigned to the application" and "Directory roles", and
   emit the group ID in the access token. (In the manifest this is `groupMembershipClaims` set to
   `ApplicationGroup, DirectoryRole`.) The engine reads product roles from these group object IDs. Directory roles add
   the `wids` claim, the person's Microsoft Entra directory roles: the gap check records from it which admin role read
   the inventory, and without it records "unknown". Microsoft emits `wids` in an access token only through this setting
   (`All` or `DirectoryRole`); adding `wids` as an optional claim did not add it in a test on a real tenant (W10-04).
8. **Token configuration > Add optional claim**, access token, `idtyp`. It tells user tokens and app-only tokens apart
   ([Access token claims reference](https://learn.microsoft.com/entra/identity-platform/access-token-claims-reference#payload-claims)).
9. **Enterprise applications >** the same app **> Properties.** Set "Assignment required" to Yes, so only assigned
   people get a token.
10. **Enterprise applications > Users and groups.** Assign each product role's Entra group to its app role. Use the
    same groups your configuration admin binds to the roles in the product's configuration (Role Group Binding rows):
    the engine matches the group IDs in the token against those rows on every call.
11. Copy the **Directory (tenant) ID** and the **Application (client) ID**.

Assigning groups to an application is a Microsoft Entra ID licensing matter. Microsoft's rule
([Manage users and groups assignment to an application](https://learn.microsoft.com/entra/identity/enterprise-apps/assign-user-or-group-access-portal)):
"Group-based assignment requires Microsoft Entra ID P1 or P2 edition." Without it, choose "Security groups" in step 7
and assign people one by one in step 10. Microsoft Entra ID leaves the groups claim out of a JWT when a person is in more groups than the overage limit of 200
([Access token claims reference](https://learn.microsoft.com/entra/identity-platform/access-token-claims-reference#payload-claims));
such a token is refused in this release with a message that names the cause.

### 2. The Claude Code client

Claude Code signs in as a registered public client of your tenant. Microsoft Entra ID also accepts a Client ID Metadata
Document as the client ID, in public preview, and Microsoft writes
([Client ID Metadata Documents in Microsoft Entra ID](https://learn.microsoft.com/entra/agent-id/client-id-metadata-documents)):
"Implementers should always prefer pre-registration of a client with Entra when possible."

1. **App registrations > New registration.** Any name, for example "Governance MCP client". Accounts in this
   organizational directory only.
2. **Authentication > Add a platform > Mobile and desktop applications.** Add the redirect URI
   `http://localhost:<port>/callback` with a fixed free port, for example `33418`. Microsoft Entra ID ignores the port
   when it matches a localhost redirect URI, so this one entry also covers `http://localhost/callback` and any other
   port; do not add a second localhost entry that differs only by port
   ([Redirect URI best practices](https://learn.microsoft.com/entra/identity-platform/reply-url)).
3. On the **API app registration > Expose an API > Add a client application**, add this client's ID and select the
   `mcp.access` scope. People then see no consent prompt. (Alternatively, add the `mcp.access` permission on this
   client under API permissions and grant admin consent.)
4. Each person connects with their own Claude Code:

   ```
   claude mcp add --transport http --client-id <client app ID> --callback-port <port> governance https://<your host>/mcp
   ```

   Claude Code reads the server's protected resource metadata, signs the person in through Microsoft Entra ID in the
   browser, and sends the token with each request. The service runs every tool as that person, stamped as an AI client
   acting for them; it never forwards the token anywhere.

Other MCP clients (for example Visual Studio Code with GitHub Copilot) follow the same pattern: one registered client
each, added to the API's authorized client applications.

### 3. Pipelines and the approval runner

App-only callers use their own workload identity: a managed identity, or an app registration with a federated
credential. Never a client secret.

1. Assign the API's app role to the workload's service principal: `Deployment.Record` for each pipeline that records
   deployments, `Approval.Write` for the approval runner, `ChangeAuthorization.Record` for the change tool's step.
   Microsoft: "Application permissions can be granted directly with app role assignments, or through a consent
   experience"
   ([New-MgServicePrincipalAppRoleAssignedTo](https://learn.microsoft.com/powershell/module/microsoft.graph.applications/new-mgserviceprincipalapproleassignedto)).
   For an app registration, the consent route is **API permissions > Add a permission > Application permissions** on
   the workload's registration, then admin consent. A managed identity has no app registration of its own, and
   Microsoft documents its assignment with Microsoft Graph PowerShell or the Azure CLI
   ([Assign an application role to a managed identity](https://learn.microsoft.com/entra/identity/managed-identities-azure-resources/assign-app-role-managed-identity-powershell)).
   The direct assignment with Microsoft Graph PowerShell works for both:

   ```
   New-MgServicePrincipalAppRoleAssignedTo -ServicePrincipalId <API service principal object ID> `
     -PrincipalId <workload service principal object ID> `
     -ResourceId <API service principal object ID> `
     -AppRoleId <ID of the Deployment.Record, Approval.Write or ChangeAuthorization.Record app role>
   ```

2. The workload requests a token for `<Application ID URI>/.default` with its own credential and calls the route.
3. A configuration admin records the same identity in the product as a Workload Grant (`deployment-recorder`,
   `approval-writer` or `authorization-reporter`). The app role lets the token through the door; the Workload Grant is what the engine checks.
   Without it the engine refuses the call.

The approval route takes only app-only tokens with `Approval.Write`. People and AI clients cannot write an approval
outcome on any route. The approval runner itself is a Power Automate template (`../flows/README.md`): it pulls waiting
requests from `/engine/v1/approval-runner/claims` and posts each answer with an `Idempotency-Key`, and since wave 10
its third flow pulls the notices of the daily check from `/engine/v1/notice-runner/claims` and delivers each by Outlook
email or a Teams chat message. Turn its routes on with `azd env set PRODUCT_APPROVAL_RUNNER_ENABLED true` once the
runner's app registration, its `Approval.Write` assignment and its Workload Grant exist.

### 4. The web app

The product's web app (the four first page designs plus the work and record pages, D-36) signs people in as a
single-page application. Its tokens are the person entry of the REST API:
the service runs each read as the person, not as an AI client.

1. **App registrations > New registration.** Any name, for example "Enterprise Applications Governance web app".
   Accounts in this organizational directory only.
2. **Authentication > Add a platform > Single-page application.** The redirect URI is the web app's address,
   `https://<your host>/app/`, exactly, with the trailing slash (`azd env get-values` prints it as
   `PRODUCT_WEB_APP_URL`). Add the same URI as the front-channel logout URL. Add a second redirect URI,
   `https://<your host>/app/blank.html`: MSAL loads that page in a hidden frame to renew a token silently, and the
   service lets only the web app's own origin frame it (`ProductWebApp.SilentSignInPage`); the web app's page itself
   is framed by no one. Without the second URI, a person signs in again each time the browser's refresh token runs out,
   about once a day. No client secret and no certificate: a single-page application has none.
3. On the **API app registration > Expose an API > Add a client application**, add this client's ID and select the
   `api.access` scope only. People then see no consent prompt, and the web app cannot ask for `mcp.access`.
4. Pass the client ID to azd: `azd env set PRODUCT_WEB_APP_CLIENT_ID <web app client ID>`. The template then switches
   the web app on, names the client in `Product:WebApp:ClientIds` and writes `/app/config.json` from the app settings.
   When the API's Application ID URI is not `api://<API client ID>`, also set `PRODUCT_WEB_APP_API_SCOPE` to
   `<Application ID URI>/api.access`.

The page is served with a Content-Security-Policy that allows only this origin and the Microsoft Entra sign-in host,
and it never sends its token anywhere but the API on the same origin.

### 5. The directory reads (optional)

`get_role_holders`, `run_owner_check`, `check_role_bindings` and `run_gap_check` read Microsoft Graph and the Power
Platform API on behalf of the person who asked (on-behalf-of flow). They are off until you set
`azd env set PRODUCT_DIRECTORY_READS Live` and provision. Then:

1. **A federated identity credential on the API app registration.** After `azd provision`, `azd env get-values` prints
   `PRODUCT_FEDERATED_CREDENTIAL_ISSUER`, `PRODUCT_FEDERATED_CREDENTIAL_SUBJECT` (the object ID of the
   `id-directory-<token>` managed identity) and `PRODUCT_FEDERATED_CREDENTIAL_AUDIENCE` (`api://AzureADTokenExchange`).
   On the API app registration, **Certificates & secrets > Federated credentials > Add credential**, scenario "Managed
   Identity", and select that identity (or enter the three values as "Other issuer"). Microsoft notes that only a
   user-assigned managed identity can serve as this credential
   ([Configure an application to trust a managed identity](https://learn.microsoft.com/entra/workload-id/workload-identity-federation-config-app-trust-managed-identity)),
   which is why the template adds one. The API app then proves itself to Microsoft Entra ID with the managed identity:
   no client secret. The service refuses to start outside Development if any client secret is configured.
2. **Delegated API permissions on the API app registration, with admin consent:** Microsoft Graph
   `GroupMember.Read.All`, `User.Read.All`, `User-LifeCycleInfo.Read.All` and `Application.Read.All`, and the Power
   Platform API permission `ResourceQuery.Resources.Read`
   ([permission reference](https://learn.microsoft.com/power-platform/admin/programmability-permission-reference)).
   Whether a smaller set is enough is not verified yet. Grant admin consent for the tenant, so no person sees a consent
   prompt.
3. **Who can run them.** The person needs the product role the tool asks for. `run_gap_check` also needs the person to
   hold one of the Microsoft Entra roles that can see the Power Platform inventory, such as Power Platform administrator
   ([access requirements](https://learn.microsoft.com/power-platform/admin/power-platform-inventory#access-requirements)).
   Microsoft documents that the inventory API "currently supports only delegated user authentication" and answers a
   service principal or managed identity with 403
   ([Power Platform inventory API](https://learn.microsoft.com/power-platform/admin/inventory-api)).
4. **Optional: Microsoft's agent registry** (wave 11). The gap check can also read the agent registry of the Microsoft
   365 admin center, through the Agent 365 Package Management API on Microsoft Graph
   (`GET /v1.0/copilot/admin/catalog/packages` and each agent's detail for its owners). It needs the delegated Microsoft
   Graph permission `CopilotPackages.Read.All` on the API app registration, with admin consent; the existing Graph
   scope then carries it, and nothing else changes in the token exchange. The person who runs it holds the AI
   Administrator or Global Administrator role, and Microsoft says the API requires a Microsoft Agent 365 licence in the
   tenant. The template does not turn it on: once all three are in place, add the app settings
   `Product__Directory__InventoryEstateKeys__0` `power-platform-inventory` and `Product__Directory__InventoryEstateKeys__1`
   `microsoft-365-agent-registry` to the function app. Until then a gap check that names no estates reads the Power
   Platform inventory alone. Guide [S7](../../../docs/setup/S7-turn-on-directory-reads.md), step 6, has the rest.

The person's token goes only to the Microsoft Entra token endpoint, which issues a new token for Microsoft Graph or the
Power Platform API; only that new token leaves the service, and no token is logged.

## Parameters

Set these with `azd env set <NAME> <value>` before `azd up`. azd passes them through `main.parameters.json`.

| azd environment value | Bicep parameter | Default | What it sets |
|---|---|---|---|
| `AZURE_LOCATION` | `location` | Asked by azd | Region for every resource. Pick one with the Flex Consumption plan |
| `PRODUCT_API_CLIENT_ID` | `apiClientId` | Asked by azd | Application (client) ID of the API app registration. Required |
| `PRODUCT_API_TENANT_ID` | `apiTenantId` | The subscription's tenant | Tenant that issues the tokens |
| `PRODUCT_API_AUDIENCE` | `apiAudience` | The API client ID | Accepted token audience. v2 tokens carry the client ID, so leave it empty |
| `PRODUCT_CUSTOM_HOST_NAME` | `customHostName` | None: no custom domain | A host name the template binds with an App Service managed certificate and SNI, such as `governance.contoso.com` (lowercase, no scheme, no path). Any other form fails the deployment before anything is bound or any app setting is written. The app then names itself `https://<host name>`, set after the binding. The DNS records come first: see [Custom domain](#custom-domain-and-the-application-id-uri) |
| `PRODUCT_CUSTOM_BASE_URL` | `customBaseUrl` | `https://<custom host name>`, else the app's default host name | Public base URL for a host the app does not bind itself (a front door or a proxy), such as `https://governance.contoso.com`. It wins when both are set; set one of the two |
| `PRODUCT_WEB_APP_CLIENT_ID` | `webAppClientId` | None: the web app is off | Application (client) ID of the web app registration (step 4) |
| `PRODUCT_WEB_APP_API_SCOPE` | `webAppApiScope` | `api://<API client ID>/api.access` | The scope the web app asks for, when the API's Application ID URI is another one |
| `PRODUCT_DEMO` | `demo` | `false` | `true` only for a demo install, whose store holds the fictional demo estate (see "A demo install" below): it allows the demo persona switch and the demo-only guards. The web app shows no data label (D-51). Never on a real install |
| `PRODUCT_DEMO_PERSONAS` | `demoPersonas` | `false` | `true` turns on the demo persona switch (D-39) of a demo install: the app runs in the environment named `Demo` and reads the fictional personas the package carries (`seed/demo-personas.json`), so the person signed in to the web app may act as any of them. Applies only with `PRODUCT_DEMO` `true` and `PRODUCT_WEB_APP_CLIENT_ID` set. Never on a real install |
| `PRODUCT_DEMO_PRESENTER_OBJECT_ID` | `demoPresenterObjectId` | Empty: off | The demo presenter (wave 10): the Microsoft Entra object ID of one real account in the tenant the approval runner sends cards in. Every card a demo persona is asked for goes to it, titled for the persona, and its answer counts as the persona's (`Product:WebApp:DemoPresenterObjectId`). Applies only with the demo persona switch on. Never on a real install |
| `PRODUCT_DEMO_PRESENTER_FROM` | `demoPresenterFrom` | Empty | Required with the presenter: a UTC date and time such as `2026-12-09T12:00:00Z` (`Product:WebApp:DemoPresenterFrom`). Only a decision whose first request a demo operator asked through the persona switch at or after it gets cards; the story's requests stay on the decision page |
| `PRODUCT_DEMO_PRESENTER_NOTICES_PER_DAY` | `demoPresenterNoticesPerDay` | `3` | The flood guard of the demo presenter's notices (wave 10, W10-03): how many reminders, escalations and flag notices the approval runner's notice flow may deliver to the presenter in one UTC day, 0 to 100 (`Product:WebApp:DemoPresenterNoticesPerDay`). 0 delivers none; the rest are settled with no message and stay recorded. Applies only with the presenter |
| `PRODUCT_APPROVAL_RUNNER_ENABLED` | `approvalRunnerEnabled` | `false` | `true` serves the approval runner's routes (the approval routes and, since wave 10, the notice routes) |
| `PRODUCT_DIRECTORY_READS` | `directoryReads` | `Off` | `Live` turns the directory reads on and adds their managed identity (step 5) |
| `PRODUCT_DUE_STATE_REFRESH_HOUR_UTC` | `dueStateRefreshHourUtc` | Empty | The UTC hour, 0 to 23, the daily check runs in (`Product:DueStateRefresh:HourUtc`): the due-state refresh, then the day's State Snapshot for the Reporting page (wave 8). Empty: the Functions timer runs nothing, and only a platform admin's run on the web app or the local server's `refresh-due-states` command runs it. The timer's other hours open no database. On a demo install the demo keeper runs once a day in the same hour (hour 0 UTC when empty). The demo kit's sandbox rebuild sets 6 |
| `PRODUCT_WORK_SIGNAL` | `workSignal` | `Blob` | Where the approval runner's work signals live (`Product:WorkSignal:Mode`): `Blob` keeps one small blob per outbox in the app's storage account (`work-signals`), so a runner poll with nothing to do answers without opening Azure SQL and the database can pause; `None` makes every poll open the database, as before. See "Idle cost" below |
| `SQL_FREE_OFFER` | `sqlFreeOffer` | `false` | `true` creates the database on the [Azure SQL Database free offer](https://learn.microsoft.com/azure/azure-sql/database/free-tier): each month 100,000 vCore seconds, 32 GB of data and 32 GB of backup free, up to 10 such databases in a subscription. Past the free amount the database stays online and the overage is billed at the serverless rate (`freeLimitExhaustionBehavior` `BillOverUsage`, the default), so the install never goes down for the rest of a month; `SQL_FREE_OFFER_WHEN_USED_UP` can change that. The offer fixes the pause delay at 15 minutes (the template sends no delay for a free database: Azure refuses one with `AutoPause`; with `AutoPause` the backups are also locally redundant only) and needs `sqlMaxSizeGB` 32 or less. **A new database only**: an existing database cannot be converted (create the install in a new subscription or resource group, or delete the database first), and leaving the offer is permanent |
| `SQL_FREE_OFFER_WHEN_USED_UP` | `sqlFreeOfferWhenUsedUp` | `BillOverUsage` | With the free offer, what the database does once the month's free amount is used: `BillOverUsage` stays online and bills the overage; `AutoPause` pauses it until the next month. `AutoPause` is a hard cap for a subscription with no spending limit and no cost alerts (a sponsorship, for example), at the price of the install being down until the month turns |
| `SQL_CLIENT_IP_ADDRESS` | `sqlClientIpAddress` | None | Public IPv4 address of the machine that runs azd, let through the SQL firewall for the migration |
| `SQL_ADMINISTRATOR_OBJECT_ID` | `sqlAdministratorObjectId` | The signed-in deployer | Object ID of the SQL server's Microsoft Entra administrator. A group is better for production |
| `SQL_ADMINISTRATOR_PRINCIPAL_TYPE` | `sqlAdministratorPrincipalType` | From the deployer | `User`, `Group` or `Application`, when `SQL_ADMINISTRATOR_OBJECT_ID` is set |
| `PRODUCT_TELEMETRY_SALT` | `telemetrySalt` | None | A random value of at least 16 characters. When set, a Key Vault holds it and telemetry carries a caller hash salted with it; when not, the service makes a random salt for each process, so the hashes change on every restart |
| `AZURE_PRINCIPAL_ID`, `AZURE_PRINCIPAL_TYPE` | `principalId`, `principalType` | Set by azd | The signed-in deployer |

Edit these in `main.parameters.json` (or add them there) when the defaults do not fit:

| Bicep parameter | Default | What it sets |
|---|---|---|
| `maximumInstanceCount` | `10` | Most instances the app scales to. Each instance keeps its own SQL connection pool |
| `alwaysReadyInstances` | `0` | Instances kept warm for HTTP. `1` avoids cold starts |
| `instanceMemoryMB` | `2048` | Memory per instance: `512`, `2048` or `4096` ([Flex Consumption instance sizes](https://learn.microsoft.com/azure/azure-functions/flex-consumption-plan#instance-sizes)) |
| `sqlMaxVCores` | `1` | Serverless maximum vCores |
| `sqlMinCapacity` | `0.5` | Serverless minimum vCores |
| `sqlAutoPauseDelayMinutes` | `15` | Idle minutes before the database pauses: 15, the Azure minimum, up to 10080; `-1` keeps it online ([serverless compute tier](https://learn.microsoft.com/azure/azure-sql/database/serverless-tier-overview)). The first request after a pause waits for the database to resume (about a minute). The free offer fixes it at 15. It was 60 before 2026-12-11 |
| `sqlMaxSizeGB` | `32` | Maximum database size |
| `sqlBackupStorageRedundancy` | `Geo` | `Local`, `Zone`, `Geo` or `GeoZone` |
| `sqlAuditing` | `true` | SQL security audit events (sign-ins, schema, permission and principal changes) to Log Analytics. Statement text is not audited |
| `sqlAllowAzureServices` | `true` | Lets Azure services reach the SQL server; needed while the app has no virtual network integration |
| `applicationInsightsEntraOnly` | `true` | Application Insights accepts only Microsoft Entra authenticated telemetry |
| `logRetentionInDays` | `90` | Log retention |
| `keyVaultPurgeProtection` | `false` | Key Vault purge protection. Recommended for production; it cannot be turned off once on |
| `sqlDatabaseName` | `product` | Database name |
| `resourceGroupName` | `rg-<environment name>` | Resource group name |
| `tags` | `{}` | Extra tags on every resource |

## Idle cost

A serverless database bills compute for every second it is online, at least its minimum vCores, and pauses only after
`sqlAutoPauseDelayMinutes` with no connection. The approval runner's flows poll the claims routes every five minutes,
so before 2026-12-11 every poll opened the database, and a demo install that nobody used never paused: nearly all of its
cost was SQL compute. Three things keep an idle install's database paused now:

- **The work signals** (`PRODUCT_WORK_SIGNAL`, `Blob` by default). One small blob per outbox in the app's own storage
  account says whether the runner's next poll may find work. The store raises it after every commit that adds an
  outbox row, after a release or an admin's retry, and after an activation; the daily check raises it too. A poll that
  ran on the database, leased nothing and saw every waiting row clears it, with a conditional write on the ETag it read
  before it read the outbox, so a raise in between always wins. While it is clear, a poll answers the same empty
  claim without opening the database. It wakes on its own at the earliest lease end or request expiry, and at most a
  day after it was cleared. A signal that cannot be read counts as work waiting. The blob holds a state, times, the
  configuration version number and a salted hash of the runner's object ID, nothing else. The app reads and writes it
  with its managed identity (Storage Blob Data Owner, already granted).
- **The timer's quiet hours.** The `due-state-refresh` timer fires every hour but opens the database only in the
  daily check's hour (and, on a demo install, the demo keeper's, the same hour).
- **A 15-minute pause delay** (`sqlAutoPauseDelayMinutes`), the shortest Azure allows.

So an idle install wakes its database about once a day, for the daily check, and when someone uses it. A new card or
notice still goes out on the next five-minute poll. An uptime probe on `/health/ready` opens the database on each call;
probe `/health/live` instead. For a demo in a new subscription, `SQL_FREE_OFFER=true` also puts the database on the free
offer, which covers about 55 online hours a month at the 0.5 vCore minimum.

A deployment can find the database paused. The migrate step then waits for it to resume, up to about two minutes,
and says so in its output.

## Deploy

You need:

- The Azure Developer CLI and the .NET 10 SDK. On Windows, PowerShell 7 for the hook.
- On the subscription: Owner, or Contributor plus Role Based Access Control Administrator (the template creates role
  assignments).
- The API app registration from step 1 above.

From `src/adapters/azure`:

```
azd auth login
azd env new <environment name>
azd env set AZURE_LOCATION <region>
azd env set PRODUCT_API_CLIENT_ID <API application (client) ID>
azd env set SQL_CLIENT_IP_ADDRESS <this machine's public IPv4 address>
azd env set PRODUCT_TELEMETRY_SALT <random value, 32 characters or more>
azd up
```

`azd up` provisions the resources, runs the post-provision hook (the SQL migrations, as you), then builds the Functions
project and uploads the package, and runs the migrations once more as the post-deploy hook, all with your own sign-in.
`azd deploy` runs the post-deploy hook too: from schema version 11 each run of the migrations fills the promoted
columns of rows an older build wrote while the new code was being deployed. Run the hook again at any time with
`azd hooks run postprovision`; the migrations are idempotent.

Then check, with the URL azd prints (`azd env get-values` lists `PRODUCT_PUBLIC_BASE_URL` and `PRODUCT_MCP_URL`):

- `GET <base URL>/health/live` and `GET <base URL>/health/ready` answer 200 with a status word only
  (`{"status":"live"}`, `{"status":"ready"}`); `ready` answers 503 with `{"status":"unavailable"}` while the database
  does not answer in time.
- `GET <base URL>/.well-known/oauth-protected-resource/mcp` answers the protected resource metadata.
- `POST <base URL>/mcp` with no token answers 401 with a `WWW-Authenticate` header that links the metadata.
- With the web app on, `GET <base URL>/app/config.json` names your tenant's sign-in, the web app's client ID and the
  API scope, and `<base URL>/app/` signs a person in and opens the Overview.

You need Node.js 22 or later with npm on the machine that runs `azd up` or `azd deploy`: the pre-package hook builds
the web app from `src/ui/harness` before the Functions project is packaged.

If the migration runs as a service principal (azd in a pipeline) instead of a person, `CREATE USER ... FROM EXTERNAL
PROVIDER` needs the SQL server's own identity to read the directory: Microsoft writes that "the Azure SQL instance
requires its own permissions to query Microsoft Graph" when the principal running the command is a service identity
(the Directory Readers role, or the Microsoft Graph permissions User.Read.All, GroupMember.Read.All and
Application.Read.All;
[Microsoft Entra authentication for Azure SQL](https://learn.microsoft.com/azure/azure-sql/database/authentication-aad-overview#permissions)).
A person running azd needs neither.

To check the template without deploying anything, build it: `az bicep build --file infra/main.bicep`. It needs no
sign-in. The `infra` check of `src/tools/ci.mjs` builds it the same way and runs `infra/test/infra.test.mjs` on the
compiled JSON; a `what-if` needs a subscription, so it is not a CI check.

## Custom domain and the Application ID URI

MCP clients ask Microsoft Entra ID for a token for the MCP URL itself, and Microsoft Entra accepts an `https`
Application ID URI only on a verified domain of the tenant. So a production install binds a custom domain:

1. Pick a host name on a domain your tenant has verified, for example `governance.contoso.com`: a subdomain, whose
   CNAME points at the app.
2. Provision once without a host name (the first `azd up`), then read the two values DNS needs:

   ```
   azd env get-values
   ```

   `PRODUCT_CUSTOM_DOMAIN_VERIFICATION_ID` is the app's custom domain verification ID and `PRODUCT_DEFAULT_HOST_NAME`
   its default host name.
3. In your DNS zone, add a TXT record `asuid.governance` with the verification ID and a CNAME `governance` to the
   default host name. Behind a DNS proxy (Cloudflare and the like) the CNAME must be DNS only, or the certificate is
   not issued. If the domain has a CAA record, it must allow the issuer of App Service managed certificates.
4. Set the host name and provision again:

   ```
   azd env set PRODUCT_CUSTOM_HOST_NAME governance.contoso.com
   azd provision
   ```

   One run binds the host name, issues an App Service managed certificate for it and binds it with SNI
   (`modules/custom-domain.bicep`); ARM waits for the certificate, which takes a few minutes. On the Flex Consumption
   plan this is a site-scoped certificate, and an app holds at most three private certificates
   ([Configure site-scoped certificates](https://learn.microsoft.com/azure/azure-functions/flex-consumption-how-to#configure-site-scoped-certificates)).
   The app then names itself `https://governance.contoso.com` (`PRODUCT_PUBLIC_BASE_URL`, `PRODUCT_MCP_URL`). Leave
   `PRODUCT_CUSTOM_BASE_URL` empty: it is for a host the app does not bind itself, and it wins when set.
5. Microsoft Entra stays by hand: add `https://governance.contoso.com/app/` to the web app registration's redirect URIs
   (and as its front-channel logout URL), and on the API app registration set the Application ID URI to
   `https://governance.contoso.com/mcp`.
6. People connect Claude Code to `https://governance.contoso.com/mcp`.

Two things to know:

- **Each provision rebinds.** The template's first step binds the host name with no certificate, so every later
  `azd provision` drops SNI for a moment before the SNI step puts it back, and some front ends may serve the default
  certificate for a few minutes after that. Plan a provision outside the hours people use the app (a demo, a working
  day).
- **Removing the domain is by hand.** azd deploys incrementally and never deletes, so clearing
  `PRODUCT_CUSTOM_HOST_NAME` and provisioning leaves the binding and the certificate in place. Delete them in the
  Azure portal (the function app, **Custom domains**, then **Certificates**), then remove the DNS records and the
  Entra URIs.

## After deployment

- The database starts empty: no configuration version is in force, so tools that need the configuration refuse with
  `configuration_unavailable`. Loading the first version (a preset, plus your client binding: Role Group Bindings with
  your group IDs, Workload Grants, Known Clients) is the engine's bootstrap of version 1, which no route or MCP tool
  calls yet (guide S1, step 7, and guide S4, part F, in `../../../docs/setup/`). The local server's `seed` command
  (`../README.md`) is not a way around this: it writes version 1 and its rows past the engine, so no person is
  recorded as the decider, and it runs only in the Development environment, for local runs and tests, or in the
  environment named `Demo`, for a demo install. Do not point it at a deployed database, except a demo install
  (below). The fictional demo binding in `../seed` is for local runs and
  demo installs only.
- **A demo install** (for showing the product, never for real data): set `PRODUCT_DEMO` to `true` before `azd up`, so
  the install runs the fictional demo estate with the persona switch; the web app shows no data label (D-51). Then seed the fictional walkthrough estate into the
  empty database with the `seed` command in the environment named `Demo`, as the person who ran azd:
  `dotnet run --project ../Product.Azure.Server -- seed --environment Demo --binding <your binding patch>
  --Product:Store:Provider=sqlserver --ConnectionStrings:Product="<the database, Authentication=Active Directory Default>"`.
  The binding patch must bind the product roles to your own Entra group IDs (a copy of `../seed/demo-binding.patch.json`
  with your IDs, kept out of source control), or nobody who signs in holds a product role. The seed runs only in the
  environment named `Demo` or in Development, and refuses any store that already has a version in force.
- **The demo persona switch** (D-39, a demo install only): one person, the demo operator, shows every role by acting as
  fictional personas in the web app. Set `PRODUCT_DEMO_PERSONAS` to `true` as well as `PRODUCT_DEMO`, with the web app
  on. The template then sets three app settings, none of them a secret: `AZURE_FUNCTIONS_ENVIRONMENT` and
  `DOTNET_ENVIRONMENT` to `Demo`, and `Product__WebApp__DemoPersonasFile` to `seed/demo-personas.json`, the fictional
  persona file the package carries (one persona per human role; `../README.md`, "The demo persona switch"). To use other
  personas, edit that file before `azd deploy`; each persona's object ID and groups must be patterned placeholders
  (`00000000-0000-4000-8000-` and twelve digits), never real IDs. Seed the database with the fictional binding as it is,
  so the personas' groups hold their roles, and with the demo estate as the rows, so each persona has a name:
  `--binding ../seed/demo-binding.patch.json --rows ../seed/demo-estate.json` in the seed command above. Then make the
  demo's open work live with the demo director, `node ../seed/demo-director.mjs --mode demo --base https://<the app's
  host>` with the operator's web app token in `PRODUCT_DEMO_TOKEN` (`../README.md`, "Make the demo's open work live"),
  so every persona has approvals and drafts waiting. The operator
  signs in with their own Microsoft Entra account and needs no product role; the page sends the persona's name in the
  `X-Product-Demo-Persona` header, and every write is stamped with the persona and the Client App label "Web app, demo
  operator". To have Claude Code act for a real person in the same demo, add a binding of your own group to a copy of
  the binding patch. Anyone who can sign in to the web app of a demo install can act as any persona, the configuration
  admin among them, so let only the demo operators sign in: turn on "Assignment required" on the API app registration's
  enterprise application and assign them. Check the switch with `GET <base URL>/app/config.json`, which lists the
  personas in `demoPersonas`. An app that names demo personas outside the Demo environment refuses to start, so if
  the app does not start and its log says the personas "work only in the Demo environment", the environment name did
  not reach the worker. It also refuses to start when
  `Product__WebApp__Demo` is not `true` (the template sets it from `PRODUCT_DEMO`), so a real install that names the
  Demo environment by mistake never serves the switch. The store keeps only the persona; the app's log keeps the
  operator's object ID with each request's correlation ID, so a write can be traced to the person who made it, and the
  request limits count the operator, not the persona.
- `azd deploy` publishes a new build. `azd provision` reapplies the infrastructure and the migrations.
- `azd down` deletes the resource group. Add `--purge` to purge the Key Vault too (not possible with purge protection
  on).

## Running the Functions app on your machine (optional)

For everyday local work, use the Kestrel server in `../Product.Azure.Server` (`../README.md`). To run the Functions
wrapper itself, you need Azure Functions Core Tools, an Azure Storage emulator (Azurite), and a `local.settings.json`
next to the project (never committed) with `FUNCTIONS_WORKER_RUNTIME` set to `dotnet-isolated`, `AzureWebJobsStorage`
set to `UseDevelopmentStorage=true`, `ConnectionStrings__Product` pointing at a database you can reach with
`Authentication=Active Directory Default`, and the `Product__PublicBaseUrl`, `Product__Auth__TenantId` and
`Product__Auth__ClientId` values. The Functions app has no development identity; every request needs a real Microsoft
Entra token.

## Not in this template yet

- Creating the app registrations, and the redirect URI and Application ID URI a custom domain needs.
- Virtual network integration with private endpoints for Azure SQL, storage and Key Vault (the private data tier
  option). Until then the SQL server allows Azure services and the app reaches every resource over public endpoints,
  always with Microsoft Entra authentication.
- The separate approval writer database principal and ledger digest storage.
- The approval runner's flows are not deployed by this template: they live in the client's Power Platform environment
  (`../flows/README.md`).
