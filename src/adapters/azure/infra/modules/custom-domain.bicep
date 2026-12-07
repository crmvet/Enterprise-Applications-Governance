// A custom host name on the function app with an App Service managed certificate (main.bicep deploys this module only
// when customHostName is set). Three steps, in this order:
// 1. the host name binding, with no certificate yet (sslState Disabled): Azure issues a managed certificate only for a
//    host name already bound to the site, and the binding itself needs the asuid TXT record and the CNAME in DNS first;
// 2. the site-scoped managed certificate for that host name (on the Flex Consumption plan a certificate belongs to the
//    site, and an app holds at most three private certificates). ARM waits for the certificate to be issued;
// 3. the same binding again with SNI and the certificate's thumbprint, in a nested deployment
//    (custom-domain-sni.bicep), because one template declares a resource only once.
// Each provision runs all three steps, so the binding drops to Disabled for a moment before SNI is back (README.md,
// "Custom domain and the Application ID URI"). An incremental deployment never deletes: clearing customHostName leaves
// the binding and the certificate in place until they are removed by hand.

@description('Name of the function app that gets the host name.')
param siteName string

@description('The custom host name, such as governance.contoso.com: lowercase, no scheme, no path, no trailing dot.')
@minLength(1)
@maxLength(253)
param hostName string

@description('Azure region of the function app: the certificate lives beside the site.')
param location string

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
    sslState: 'Disabled'
  }
}

resource certificate 'Microsoft.Web/sites/certificates@2024-11-01' = {
  parent: site
  name: 'managed-${replace(hostName, '.', '-')}'
  location: location
  properties: {
    canonicalName: hostName
  }
  dependsOn: [
    binding
  ]
}

module sni 'custom-domain-sni.bicep' = {
  name: 'custom-domain-sni'
  params: {
    siteName: siteName
    hostName: hostName
    thumbprint: certificate.properties.thumbprint
  }
}

output hostName string = hostName
output certificateName string = certificate.name
