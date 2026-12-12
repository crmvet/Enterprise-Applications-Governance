// Azure SQL logical server with Microsoft Entra-only authentication (no SQL logins, no passwords) and one serverless
// General Purpose database. The Microsoft Entra administrator is the deploying person (or a group); the function
// app's managed identity becomes a contained database user later, when the post-provision hook runs the migration
// scripts as that administrator.
//
// With useFreeLimit the database is created on the Azure SQL Database free offer (each month 100,000 vCore seconds, 32 GB
// of data and 32 GB of backup free, up to 10 such databases a subscription): the auto-pause delay is then fixed at 15
// minutes, the size at most 32 GB, and past the free amount the database stays online and bills the overage
// (BillOverUsage), so a demo never goes down. The offer applies only to a new database: an existing one cannot be
// converted, and leaving the offer is permanent.

@description('Logical server name.')
param serverName string

@description('Database name.')
param databaseName string

@description('Azure region.')
param location string

@description('Tags for every resource.')
param tags object

@description('Display name recorded for the Microsoft Entra administrator. Azure SQL matches the administrator by object ID.')
param administratorLogin string

@description('Object ID of the Microsoft Entra administrator: a user, a group or a service principal.')
param administratorObjectId string

@description('Kind of the Microsoft Entra administrator.')
@allowed([
  'User'
  'Group'
  'Application'
])
param administratorPrincipalType string

@description('Allow connections from Azure services. Needed while the function app has no virtual network integration.')
param allowAzureServices bool

@description('Public IPv4 address allowed to connect, for the post-provision migration from the deploying machine. Empty adds no rule.')
param clientIpAddress string

@description('Public network access to the logical server.')
@allowed([
  'Enabled'
  'Disabled'
])
param publicNetworkAccess string

@description('Serverless maximum vCores.')
@allowed([
  1
  2
  4
  6
  8
  10
  12
  14
  16
])
param maxVCores int

@description('Serverless minimum vCores, as a decimal string such as 0.5.')
param minCapacity string

@description('Minutes of inactivity before the database pauses. -1 keeps it online. The free offer fixes it at 15.')
param autoPauseDelayMinutes int

@description('Create the database on the Azure SQL Database free offer, billing the overage past the free amount. A new database only.')
param useFreeLimit bool = false

@description('With the free offer, what happens once the month\'s free amount is used: BillOverUsage stays online and bills the overage; AutoPause pauses the database until the next month.')
@allowed([
  'BillOverUsage'
  'AutoPause'
])
param freeLimitExhaustionBehavior string = 'BillOverUsage'

@description('Maximum database size in GB.')
@minValue(1)
@maxValue(4096)
param maxSizeGB int

@description('Backup storage redundancy.')
@allowed([
  'Local'
  'Zone'
  'Geo'
  'GeoZone'
])
param backupStorageRedundancy string

@description('Send SQL security audit events (sign-ins, schema, permission and principal changes) to the Log Analytics workspace.')
param enableAuditing bool

@description('Log Analytics workspace resource ID for audit events.')
param logAnalyticsWorkspaceId string

resource server 'Microsoft.Sql/servers@2023-08-01' = {
  name: serverName
  location: location
  tags: tags
  properties: {
    version: '12.0'
    minimalTlsVersion: '1.2'
    publicNetworkAccess: publicNetworkAccess
    restrictOutboundNetworkAccess: 'Disabled'
    administrators: {
      administratorType: 'ActiveDirectory'
      azureADOnlyAuthentication: true
      login: administratorLogin
      sid: administratorObjectId
      tenantId: tenant().tenantId
      principalType: administratorPrincipalType
    }
  }
}

// The free offer's own limits: 32 GB at most, and the fixed 15-minute auto-pause delay.
var freeOfferSizeOk = !useFreeLimit || maxSizeGB <= 32
var checkedMaxSizeGB = freeOfferSizeOk ? maxSizeGB : fail('The Azure SQL Database free offer holds at most 32 GB: set sqlMaxSizeGB to 32 or less, or turn the free offer off.')

var baseDatabaseProperties = {
  collation: 'SQL_Latin1_General_CP1_CI_AS'
  minCapacity: json(minCapacity)
  maxSizeBytes: checkedMaxSizeGB * 1073741824
  zoneRedundant: false
  requestedBackupStorageRedundancy: backupStorageRedundancy
}

// The free offer fixes the auto-pause delay at 15 minutes, and Azure refuses any value for it on a free database whose
// exhaustion behavior is AutoPause (ProvisioningDisabled, seen 2026-12-12), so a free database sends none.
var pauseProperties = useFreeLimit
  ? {}
  : {
      autoPauseDelay: autoPauseDelayMinutes
    }

// API version 2023-08-01 carries useFreeLimit and freeLimitExhaustionBehavior.
// With AutoPause the free database keeps locally redundant backups only (free tier FAQ; Azure refuses Geo with
// ProvisioningDisabled, seen 2026-12-12), whatever backupStorageRedundancy says.
var freeOfferProperties = useFreeLimit
  ? union(
      {
        useFreeLimit: true
        freeLimitExhaustionBehavior: freeLimitExhaustionBehavior
      },
      freeLimitExhaustionBehavior == 'AutoPause' ? { requestedBackupStorageRedundancy: 'Local' } : {}
    )
  : {}

resource database 'Microsoft.Sql/servers/databases@2023-08-01' = {
  parent: server
  name: databaseName
  location: location
  tags: tags
  sku: {
    name: 'GP_S_Gen5'
    tier: 'GeneralPurpose'
    family: 'Gen5'
    capacity: maxVCores
  }
  properties: union(baseDatabaseProperties, pauseProperties, freeOfferProperties)
}

resource allowAzure 'Microsoft.Sql/servers/firewallRules@2023-08-01' = if (allowAzureServices) {
  parent: server
  name: 'AllowAllWindowsAzureIps'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

resource allowClient 'Microsoft.Sql/servers/firewallRules@2023-08-01' = if (!empty(clientIpAddress)) {
  parent: server
  name: 'deploying-machine'
  properties: {
    startIpAddress: clientIpAddress
    endIpAddress: clientIpAddress
  }
}

// Server-level auditing to Log Analytics goes through the master database's diagnostic setting.
resource master 'Microsoft.Sql/servers/databases@2023-08-01' existing = {
  parent: server
  name: 'master'
}

resource auditDiagnostics 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = if (enableAuditing) {
  scope: master
  name: 'sql-security-audit'
  properties: {
    workspaceId: logAnalyticsWorkspaceId
    logs: [
      {
        category: 'SQLSecurityAuditEvents'
        enabled: true
      }
    ]
  }
}

// Security-relevant events only. Statement text is not audited, so row contents never reach the logs.
resource auditing 'Microsoft.Sql/servers/auditingSettings@2023-08-01' = if (enableAuditing) {
  parent: server
  name: 'default'
  properties: {
    state: 'Enabled'
    isAzureMonitorTargetEnabled: true
    auditActionsAndGroups: [
      'SUCCESSFUL_DATABASE_AUTHENTICATION_GROUP'
      'FAILED_DATABASE_AUTHENTICATION_GROUP'
      'DATABASE_PRINCIPAL_CHANGE_GROUP'
      'DATABASE_ROLE_MEMBER_CHANGE_GROUP'
      'DATABASE_PERMISSION_CHANGE_GROUP'
      'SCHEMA_OBJECT_CHANGE_GROUP'
      'SCHEMA_OBJECT_PERMISSION_CHANGE_GROUP'
    ]
  }
  dependsOn: [
    auditDiagnostics
  ]
}

output serverName string = server.name
output serverFqdn string = server.properties.fullyQualifiedDomainName
output databaseName string = database.name
