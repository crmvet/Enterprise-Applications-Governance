// Every app setting of the function app, written in one place after the identity has its role assignments.
// No setting holds a secret: storage, Azure SQL and Application Insights use the app's managed identity, and the
// telemetry salt is a Key Vault reference. This resource replaces the full set on every provision, so settings added
// by hand in the portal do not survive "azd provision"; add them here instead.

@description('Function app name.')
param functionAppName string

@description('Storage account name for the host (AzureWebJobsStorage).')
param storageAccountName string

@description('Application Insights connection string.')
param applicationInsightsConnectionString string

@description('Application Insights accepts only Microsoft Entra authenticated telemetry.')
param applicationInsightsEntraOnly bool

@description('Fully qualified domain name of the Azure SQL logical server.')
param sqlServerFqdn string

@description('Azure SQL database name.')
param sqlDatabaseName string

@description('Public base URL of the service, with no trailing slash. Empty uses the app\'s default host name.')
param publicBaseUrl string

@description('Microsoft Entra sign-in authority host.')
param authInstance string

@description('Microsoft Entra tenant ID that issues the tokens the API accepts.')
param authTenantId string

@description('Application (client) ID of the API app registration.')
param apiClientId string

@description('Accepted token audience. Empty means the API client ID, which is the audience of v2 access tokens.')
param apiAudience string

@description('Key Vault name holding the telemetry salt. Empty means no salt, so telemetry carries no caller hash.')
param keyVaultName string

@description('Name of the telemetry salt secret.')
param telemetrySaltSecretName string

@description('Application (client) ID of the web app registration. Empty leaves the web app off.')
param webAppClientId string

@description('The scope the web app asks for. Empty means api://<API client ID>/api.access.')
param webAppApiScope string

@description('A demo install: the web app shows the demo badge.')
param demo string

@description('The demo persona switch (D-39): true or false. Applies only with demo true and the web app on.')
param demoPersonas string

@description('The demo presenter\'s object ID (wave 10), or empty. Applies only with the demo persona switch.')
param demoPresenterObjectId string = ''

@description('When the demo presenter starts to get cards, a UTC date and time, or empty.')
param demoPresenterFrom string = ''

@description('How many notices the demo presenter may get in one UTC day, 0 to 100 (wave 10).')
param demoPresenterNoticesPerDay string = '3'

@description('Serve the approval runner\'s routes: true or false.')
param approvalRunnerEnabled string

@description('Directory reads: Off or Live.')
param directoryReads string

@description('Client ID of the directory reads\' user-assigned managed identity. Empty when the reads are off.')
param directoryIdentityClientId string

@description('The UTC hour, 0 to 23, the daily check runs in, or empty to leave the timer off.')
param dueStateRefreshHourUtc string = ''

@description('Where the approval runner\'s work signals live: Blob (the default; an idle poll opens no database) or None (every poll opens the database).')
@allowed([
  'Blob'
  'None'
])
param workSignal string = 'Blob'

@description('Blob endpoint of the app\'s storage account, ending with a slash: the work signals\' home.')
param storageBlobEndpoint string = ''

@description('Blob container of the work signals.')
param workSignalContainerName string = 'work-signals'

resource site 'Microsoft.Web/sites@2024-04-01' existing = {
  name: functionAppName
}

var baseUrl = empty(publicBaseUrl) ? 'https://${site.properties.defaultHostName}' : publicBaseUrl

var coreSettings = {
  // Host storage with the system-assigned identity (no account key).
  AzureWebJobsStorage__accountName: storageAccountName
  AzureWebJobsStorage__credential: 'managedidentity'
  // The catch-all route also answers the root path, so the platform's default home page is off.
  AzureWebJobsDisableHomepage: 'true'
  APPLICATIONINSIGHTS_CONNECTION_STRING: applicationInsightsConnectionString
  // Azure SQL with the app's managed identity: no user name, no password.
  ConnectionStrings__Product: 'Server=tcp:${sqlServerFqdn},1433;Database=${sqlDatabaseName};Authentication=Active Directory Managed Identity;Encrypt=True;TrustServerCertificate=False;Connect Timeout=60;'
  Product__PublicBaseUrl: baseUrl
  Product__Auth__Instance: authInstance
  Product__Auth__TenantId: authTenantId
  Product__Auth__ClientId: apiClientId
  Product__Auth__Audience: empty(apiAudience) ? apiClientId : apiAudience
}

// The web app is served by this app under /app. Its client ID also makes its tokens the person entry of the REST API.
var webAppSettings = empty(webAppClientId)
  ? {
      Product__WebApp__Enabled: 'false'
    }
  : {
      Product__WebApp__Enabled: 'true'
      Product__WebApp__ClientIds__0: webAppClientId
      Product__WebApp__TenantId: authTenantId
      Product__WebApp__ApiScope: webAppApiScope
      Product__WebApp__Demo: demo
    }

// The demo persona switch (D-39), only for a demo install with the web app on. The app must run in the environment
// named Demo, or it refuses to start with demo personas: AZURE_FUNCTIONS_ENVIRONMENT names the environment of a function
// app, and DOTNET_ENVIRONMENT is the .NET host's own setting, set too in case the worker reads that one. The personas
// are the fictional ones the package carries (seed/demo-personas.json): names, labels and fictional IDs, no secret.
var demoPersonasOn = demo == 'true' && demoPersonas == 'true' && !empty(webAppClientId)
var demoPersonaSettings = demoPersonasOn
  ? {
      AZURE_FUNCTIONS_ENVIRONMENT: 'Demo'
      DOTNET_ENVIRONMENT: 'Demo'
      Product__WebApp__DemoPersonasFile: 'seed/demo-personas.json'
    }
  : {}

// The demo presenter (wave 10), only with the persona switch: every card a demo persona is asked for goes to this one
// real account, and its answer counts as the persona's; so does every notice of the daily check, at most
// demoPresenterNoticesPerDay in one UTC day (W10-03). The app checks the values when it starts.
var demoPresenterSettings = demoPersonasOn && !empty(demoPresenterObjectId)
  ? {
      Product__WebApp__DemoPresenterObjectId: demoPresenterObjectId
      Product__WebApp__DemoPresenterFrom: demoPresenterFrom
      Product__WebApp__DemoPresenterNoticesPerDay: demoPresenterNoticesPerDay
    }
  : {}

// The approval runner's routes and the directory reads. The directory reads use a user-assigned managed identity as the
// API app registration's federated credential: no client secret anywhere.
var runnerAndDirectorySettings = union(
  {
    Product__ApprovalRunner__Enabled: approvalRunnerEnabled
    Product__Directory__Mode: directoryReads
  },
  empty(directoryIdentityClientId)
    ? {}
    : {
        Product__Directory__Credential__SourceType: 'SignedAssertionFromManagedIdentity'
        Product__Directory__Credential__ManagedIdentityClientId: directoryIdentityClientId
      }
)

// The daily check (the due-state refresh, then the day's State Snapshot, wave 8): on only when the install names its hour.
var dueStateSettings = empty(dueStateRefreshHourUtc)
  ? {}
  : {
      Product__DueStateRefresh__HourUtc: dueStateRefreshHourUtc
    }

// The approval runner's work signals (demo idle cost, 2026-12-11): one blob per outbox in the app's own storage account,
// read and written with the app's managed identity (Storage Blob Data Owner). A runner poll that finds its signal idle
// answers without opening Azure SQL, so the serverless database can pause. None: every poll opens the database.
var workSignalSettings = workSignal == 'Blob' && !empty(storageBlobEndpoint)
  ? {
      Product__WorkSignal__Mode: 'Blob'
      Product__WorkSignal__BlobServiceUri: storageBlobEndpoint
      Product__WorkSignal__Container: workSignalContainerName
    }
  : {
      Product__WorkSignal__Mode: 'None'
    }

var entraTelemetrySettings = applicationInsightsEntraOnly
  ? {
      APPLICATIONINSIGHTS_AUTHENTICATION_STRING: 'Authorization=AAD'
    }
  : {}

var saltSettings = empty(keyVaultName)
  ? {}
  : {
      Product__TelemetrySalt: '@Microsoft.KeyVault(VaultName=${keyVaultName};SecretName=${telemetrySaltSecretName})'
    }

resource appSettings 'Microsoft.Web/sites/config@2024-04-01' = {
  parent: site
  name: 'appsettings'
  properties: union(coreSettings, webAppSettings, demoPersonaSettings, demoPresenterSettings, runnerAndDirectorySettings, dueStateSettings, workSignalSettings, entraTelemetrySettings, saltSettings)
}

output publicBaseUrl string = baseUrl
