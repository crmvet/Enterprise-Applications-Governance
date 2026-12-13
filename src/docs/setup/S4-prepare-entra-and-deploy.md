# Guide S4. Prepare Microsoft Entra ID and deploy the product to Azure

- **Status:** 0.3 draft, 2026-11-28 (part F: the `bootstrap` command). The steps of this guide have not been run against an organization's own tenant or subscription. The azd template in `src/adapters/azure/infra/` compiles with `az bicep build`; it has deployed the demo install with fictional data, and no real install.
- **Guide set:** setup guides S1 to S7 and admin guides A1 to A4. Index: [README](../README.md).
- **See also:** [install.md](../install.md), [admin.md](../admin.md#roles-and-access); [`src/adapters/azure/README.md`](../../adapters/azure/README.md) and [`src/adapters/azure/infra/README.md`](../../adapters/azure/infra/README.md).
- **Open design questions that touch this guide:** 12 (marker below).

## Purpose

The first release is designed to run in the client's own Azure subscription: one Azure Functions app on the Flex Consumption plan hosts the API, the product's MCP server, the engine and the product's web app, over Azure SQL Database, behind Microsoft Entra ID sign-in. This guide puts the work in order: the role groups, the app registrations, the deployment and the first checks. The click-by-click steps live in `src/adapters/azure/infra/README.md`; this guide points to its sections instead of copying them, and adds what the product needs from each step.

At the end of this guide the service answers, but no configuration version is in force yet. Version 1 comes from guide [S1](S1-pick-presets-and-overlays.md), step 7, through the local server's `bootstrap` command, which is tested on the SQLite store and has not run against a real install yet (part F).

## Who

| Who | Part |
|---|---|
| The client's Entra admin | Creates the role groups and the app registrations, assigns groups to app roles, grants admin consent. Needs Cloud Application Administrator or Application Administrator for the app registrations, Groups Administrator (or User Administrator) for the groups, and a role that can grant tenant-wide admin consent |
| The client's Azure team | Runs `azd up` signed in as themselves. Needs Owner, or Contributor plus Role Based Access Control Administrator, on the subscription (the template creates role assignments) |
| The client's platform owner | Decides the custom domain, which optional parts go on now (web app, approval runner, directory reads), and who holds the SQL administrator role (open point 3) |
| The client's configuration admin | Collects the group object IDs for the client binding patch (guide S1, step 8) |

## Prerequisites

- **Microsoft Entra ID P1 or P2** in the client's tenant. People get product roles only through Entra groups, never by a direct assignment, and Microsoft says: "Group-based assignment requires Microsoft Entra ID P1 or P2 edition." Without it, see open point 2.
- **A verified domain** for the MCP endpoint's host name. MCP clients ask for a token for the MCP URL itself, so the API's Application ID URI is `https://<host>/mcp`, and Microsoft Entra accepts an `https` Application ID URI only on a verified custom domain or the tenant's initial domain. Until the domain is bound, the default `api://<api-client-id>` works for health, metadata, the REST API and the pipeline routes, but not for Claude Code.
- **Tools on the machine that runs the deployment:** the Azure Developer CLI, the .NET 10 SDK, Node.js 22 or later with npm (the pre-package hook builds the web app), and on Windows PowerShell 7 for the post-provision hook.
- **Decisions made before you start:** the region (one that offers the Flex Consumption plan), the environment name, a random telemetry salt of at least 16 characters (32 or more is better), and the preset with its overlays (guide S1, steps 1 to 6).

## Steps

### Part A. One Entra group per product role

1. **Create the groups.** One security group per human product role the chosen preset uses, with assigned membership. The 14 role keys of the shipped presets are `requester`, `maker`, `application-owner`, `data-owner`, `architect`, `change-manager`, `change-board`, `pmo`, `ai-lead`, `security-reviewer`, `platform-admin`, `configuration-admin`, `auditor` and `reader`. A good name is `<product>-role-<role-key>`. Starter and the small team overlay may let one group carry several roles (guide S1).
2. **Keep the groups flat.** Members are users, added directly. Microsoft: a group assignment "doesn't cascade to nested groups", and the groups claim option "Groups assigned to the application" includes a group only when the user is a direct member. A nested member gets no role.
3. **Keep workloads out.** No service principal, managed identity, agent identity or device in a role group. Microsoft: "if you add a service principal to a group, and then assign an app role to that group, Microsoft Entra ID doesn't add the `roles` claim to tokens it issues." Pipelines and the approval runner get their workload role directly, recorded as a Workload Grant (guides [S5](S5-connect-the-approval-runner.md) and [S6](S6-connect-pipeline-record-steps.md), and [A3](../admin/A3-workload-grants.md)). WORKING DEFAULT (open design question 12)
4. **Name the holders.** At least two people in every group of a role that approves, so a deputy exists (the design flags a role with fewer, and blocks nothing). Give each group an owner from the role's accountable side.
5. **Write down each group's object ID** against its role key. These IDs are client facts: they go into the client binding patch, which lives in the client's own private repository and never in a public preset (V44).

### Part B. The API app registration

Follow `infra/README.md`, section "1. The API app registration". What the product relies on:

| Setting | Value | Why the product needs it |
|---|---|---|
| Access token version | `api.requestedAccessTokenVersion` = 2 | The service accepts v2 access tokens only, whose audience is the client ID |
| Application ID URI | `https://<host>/mcp`, no trailing slash | The MCP resource URL; Claude Code asks for a token for it |
| Delegated scopes | `mcp.access` (MCP clients) and `api.access` (the web app), both "Admins only" | The MCP endpoint takes `mcp.access`; the REST API takes `api.access` |
| App roles for people | One per role key above, allowed member types "Users/Groups", the role key as the value | The assignment admits people and keeps each group's role visible in Entra |
| App roles for workloads | `Deployment.Record` and `Approval.Write`, allowed member type "Applications" | The record endpoint and the approval runner's routes take only app-only tokens with these roles |
| Groups claim | "Groups assigned to the application" and "Directory roles", group IDs in the access token (`groupMembershipClaims` = `ApplicationGroup, DirectoryRole`) | The engine matches these group object IDs against the Role Group Binding rows on every call, and never trusts a role named in the request. Directory roles add the `wids` claim, which the gap check records as the admin role it read the inventory with ("unknown" without it) |
| Optional claim | `idtyp` in the access token | Tells user tokens and app-only tokens apart |
| Enterprise application | Assignment required = Yes; each role group assigned to its app role | Only assigned people get a token at all |

Two things to know:

- **The engine reads groups, not the `roles` claim, for people.** A person whose group is assigned to an app role but not bound in the configuration in force gets no product role. A person in a bound group gets the role whatever the token's `roles` claim says. Matching by app role value is a proposal (the Azure binding's [`ENGINE-CHANGES-NEEDED.md`](../../adapters/azure/ENGINE-CHANGES-NEEDED.md), item 6).
- **Overage.** Microsoft leaves the groups claim out of a JWT when the person is in more groups than the limit of 200. With "Groups assigned to the application", only the product's role groups count, so overage is unlikely; a token whose groups overflowed is refused with a plain message.

### Part C. The client registrations

Each is a separate app registration, created only when its part goes on:

| Registration | Guide | Notes |
|---|---|---|
| The Claude Code client (a public client) | [S2](S2-connect-claude-code.md), path 1; `infra/README.md`, section 2 | Pre-authorized for `mcp.access` only |
| The web app (a single-page application) | `infra/README.md`, section 4 | Redirect URIs `https://<host>/app/` exactly and `https://<host>/app/blank.html` (silent renewal); pre-authorized for `api.access` only; pass its client ID as `PRODUCT_WEB_APP_CLIENT_ID` |
| The approval runner's identity | [S5](S5-connect-the-approval-runner.md) | App role `Approval.Write`, plus a Workload Grant |
| Each pipeline's identity | [S6](S6-connect-pipeline-record-steps.md) | App role `Deployment.Record`, plus a Workload Grant |
| The directory reads' federated credential (on the API app registration itself) | [S7](S7-turn-on-directory-reads.md) | Optional |

The web app's tokens act as the person: the REST API admits the person entry only when the token's verified `azp` is one of the web app client IDs the host declares. Any other client with a token for the same API is treated as an AI client acting for the person, and must pass the Known Client check. On the person entry the REST API serves the write tools too, checked by the Tool Policy and the engine exactly as for an AI client on the MCP endpoint. An AI client on the REST API gets the read tools only and writes through the MCP endpoint.

### Part D. Deploy with azd

From `src/adapters/azure`, signed in as yourself (`azd auth login`). The full list of values and defaults is in `infra/README.md`, sections "Parameters" and "Deploy".

```
azd auth login
azd env new <environment-name>
azd env set AZURE_LOCATION <region>
azd env set PRODUCT_API_CLIENT_ID <api-client-id>
azd env set SQL_CLIENT_IP_ADDRESS <this machine's public IPv4 address>
azd env set PRODUCT_TELEMETRY_SALT <random value, 32 characters or more>
azd up
```

1. **Leave the optional parts off for the first deployment** unless their registrations already exist: `PRODUCT_WEB_APP_CLIENT_ID` unset (the web app stays off), `PRODUCT_APPROVAL_RUNNER_ENABLED` false (guide S5 turns it on), `PRODUCT_DIRECTORY_READS` `Off` (guide S7 turns it on).
2. **What `azd up` does, all with your own sign-in:** it provisions the resources, runs the post-provision hook (the SQL migrations as you, which create the tables, the row-level security policies and the app's managed identity as a contained database user), builds the web app and the Functions project, and uploads the package. No step uses a password, a client secret or a storage key.
3. **The SQL administrator.** By default the SQL server's Microsoft Entra administrator is the person who ran azd. For production, set `SQL_ADMINISTRATOR_OBJECT_ID` to a group and keep that group for break-glass accounts (guide [A2](../admin/A2-urgent-revoke-and-break-glass.md), part B). See open point 3 for who then runs later migrations.
4. **Bind the custom domain** as `infra/README.md`, section "Custom domain and the Application ID URI", describes: read `PRODUCT_CUSTOM_DOMAIN_VERIFICATION_ID` and `PRODUCT_DEFAULT_HOST_NAME` with `azd env get-values` after the first provision, add the `asuid.<label>` TXT record and the `<label>` CNAME (DNS only behind a DNS proxy), then `azd env set PRODUCT_CUSTOM_HOST_NAME <host>` and `azd provision`, which binds the host name with an App Service managed certificate and SNI. Then add `https://<host>/app/` to the web app registration's redirect URIs and set the API's Application ID URI to `https://<host>/mcp`. Plan each later provision outside demo hours: it drops SNI for a moment.
5. **Turn on the web app** once its registration exists: `azd env set PRODUCT_WEB_APP_CLIENT_ID <web-client-id>` and `azd provision`.

### Part E. First checks, before version 1

Use the base URL azd prints (`azd env get-values` lists `PRODUCT_PUBLIC_BASE_URL` and `PRODUCT_MCP_URL`).

1. `GET https://<host>/health/live` and `GET https://<host>/health/ready` answer 200 with a status word only (`{"status":"live"}`, `{"status":"ready"}`). `ready` also proves the database answers within `Product:Health:ReadyTimeoutSeconds` (default 5 seconds); otherwise it answers 503 with `{"status":"unavailable"}`.
2. `GET https://<host>/.well-known/oauth-protected-resource/mcp` answers the protected resource metadata: the resource `https://<host>/mcp` and the tenant's v2.0 issuer as its authorization server.
3. `POST https://<host>/mcp` with no token answers 401 with `WWW-Authenticate: Bearer resource_metadata="https://<host>/.well-known/oauth-protected-resource/mcp"`.
4. A signed-in call that needs the configuration answers `configuration_unavailable` ("No configuration version is in force, so the engine cannot answer. Bootstrap version 1 first."). That is the expected state until version 1 exists.
5. With the web app on, `GET https://<host>/app/config.json` names the tenant's sign-in, the web app's client ID and the API scope, and holds no secret.
6. In the Azure portal: the function app has publishing passwords off and HTTPS only; the SQL server has Microsoft Entra-only authentication; the storage account has shared key access off.

### Part F. Version 1 and the client binding patch (built; not yet run against a real install)

The engine has the bootstrap operation (version 1 accepted directly by the installing person, recorded as a configuration change decision), and it takes the client binding patch, so version 1 binds the roles. Its entry point is the local server's `bootstrap` command, run against the install's database by whoever can run the migrations, with no HTTP route ([install.md](../install.md#install-from-version-1)). The command checks the presets and the binding patch, records the Principal Reference of each group the patch binds, and passes the patch to the engine, so version 1 binds the roles. It is built and tested on the SQLite store and has not run against a real install yet. The local server's `seed` command is not a way around this: it refuses every environment but Development and the environment named `Demo` (a demo install with fictional data), and it writes version 1 and its rows past the engine, for local runs, tests and demo installs only. Guide S1, steps 7 and 8, describes the designed steps and their open points.

## Checks

- Every role key the preset uses has exactly one group, every group is assigned to its app role, and no group has a nested group, a service principal or a device as a member.
- The API app registration's manifest shows `requestedAccessTokenVersion` 2, `groupMembershipClaims` `ApplicationGroup, DirectoryRole` and the `idtyp` optional claim.
- The enterprise application has Assignment required = Yes, and its Users and groups list shows only the role groups (and, later, no user assigned directly; see open point 2).
- The six checks of part E pass (the fifth only with the web app on).
- No file in the client's repository holds a secret; the binding patch with the group IDs is in the client's private repository only.

## Open points

1. **The bootstrap command has not run against a real install yet** (guide S1, open points 1 and 2). It writes version 1 with the binding patch on the SQLite store in the host tests; on an install's Azure SQL database it is untested, so part F is the first step to check there.
2. **Without Entra ID P1.** `infra/README.md` offers "Security groups" in the groups claim and people assigned one by one. The engine still reads roles from group IDs, so people still get roles only through groups, but `check_role_bindings` then reports every person as holding a role directly (it lists every user app role assignment with no Workload Grant), the finding for a role assigned to a person directly. Either the product states that P1 is required, or the check learns to tell a "Default Access" assignment from a role assignment. Proposal: state P1 as a requirement of the Azure binding.
3. **Who runs later migrations** once the SQL administrator is a break-glass group (guide A2, part B, step 3). The post-provision hook runs the migrations as the person who runs azd, and creating the app's database user needs the SQL administrator. Proposal: a deployment group, PIM-eligible, that is the SQL administrator only while a migration runs, separate from the break-glass accounts; the security design would need to say so.
4. **The private data tier option** (private endpoints for Azure SQL, storage and Key Vault) is not in the template. Until it is, the SQL server allows Azure services and every hop uses Microsoft Entra authentication over public endpoints (the security design recommends the hybrid option).

## Microsoft facts used

| Fact | Source | Checked |
|---|---|---|
| "Group-based assignment requires Microsoft Entra ID P1 or P2 edition."; "When you assign a group to an application, only users in the group have access. The assignment doesn't cascade to nested groups." | https://learn.microsoft.com/entra/identity/enterprise-apps/assign-user-or-group-access-portal | 2026-11-23 |
| `groupMembershipClaims` `ApplicationGroup` "Emits only the groups that are explicitly assigned to the application and that the user is a member of" | https://learn.microsoft.com/entra/identity/hybrid/connect/how-to-connect-fed-group-claims | 2026-11-23 |
| "Groups assigned to the application" includes a group only when the user is a direct member; keep the number of groups under the overage limit of 200 | https://learn.microsoft.com/security/zero-trust/develop/configure-tokens-group-claims-app-roles | 2026-11-23 |
| "Currently, if you add a service principal to a group, and then assign an app role to that group, Microsoft Entra ID doesn't add the `roles` claim to tokens it issues."; "App roles can also be assigned to the service principal for another application, or to the service principal for a managed identity." | https://learn.microsoft.com/entra/identity-platform/howto-add-app-roles-in-apps | 2026-11-23 |
| An `https` Application ID URI needs a verified custom domain or the tenant's initial domain; the value must not end with a slash | https://learn.microsoft.com/entra/identity-platform/identifier-uri-restrictions | 2026-11-23 |
| For an MCP server, "An HTTPS endpoint with a nonempty path and no trailing slash" and "Set the Application ID URI to the MCP server's canonical endpoint URL" | https://learn.microsoft.com/entra/agent-id/secure-mcp-server-with-entra-id | 2026-11-23 |
