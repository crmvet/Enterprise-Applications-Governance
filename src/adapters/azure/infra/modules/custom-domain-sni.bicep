// The second state of the custom host name binding (custom-domain.bicep): SNI with the managed certificate's
// thumbprint. It is a nested deployment because the first state, with sslState Disabled, is declared in the parent
// template, and one template declares a resource only once.

@description('Name of the function app that has the host name.')
param siteName string

@description('The custom host name, already bound to the site.')
@minLength(1)
@maxLength(253)
param hostName string

@description('Thumbprint of the managed certificate issued for the host name.')
@minLength(1)
param thumbprint string

resource site 'Microsoft.Web/sites@2024-04-01' existing = {
  name: siteName
}

resource binding 'Microsoft.Web/sites/hostNameBindings@2024-04-01' = {
  parent: site
  name: hostName
  properties: {
    siteName: siteName
    hostNameType: 'Verified'
    customHostNameDnsRecordType: 'CName'
    sslState: 'SniEnabled'
    thumbprint: thumbprint
  }
}
