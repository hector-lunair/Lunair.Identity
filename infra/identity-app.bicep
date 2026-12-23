// The identity provider's container. Deploy to rg-lunair-identity-prd, after identity.bicep and
// once the certificates are in the Key Vault.

param location string = resourceGroup().location

@description('Tag of the lunair-identity image, such as 317d21d0706d-1.')
param imageTag string

@description('Turn on once the DNS records exist. Turning it off later takes the domain offline.')
param useDomain bool

param domain string = 'identity.lunair.mx'
param sharedResourceGroup string = 'rg-lunair-shared-prd'

resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' existing = {
  name: 'crlunairprd'
  scope: resourceGroup(sharedResourceGroup)
}

resource environment 'Microsoft.App/managedEnvironments@2025-07-01' existing = {
  name: 'cae-lunair-prd'
  scope: resourceGroup(sharedResourceGroup)
}

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: 'id-lunair-identity-prd'
}

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' existing = {
  name: 'kv-lunair-identity-prd'
}

var secretNames = ['database-connection-string', 'signing-certificate', 'encryption-certificate']

resource app 'Microsoft.App/containerApps@2025-07-01' = {
  name: 'ca-lunair-identity-prd'
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${identity.id}': {} }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      registries: [
        { server: registry.properties.loginServer, identity: identity.id }
      ]
      secrets: [
        for name in secretNames: {
          name: name
          keyVaultUrl: '${vault.properties.vaultUri}secrets/${name}'
          identity: identity.id
        }
      ]
      ingress: {
        external: true
        targetPort: 8080
        // Auto uses the certificate below as soon as Azure has issued it.
        customDomains: useDomain ? [{ name: domain, bindingType: 'Auto' }] : []
      }
    }
    template: {
      containers: [
        {
          name: 'identity'
          image: '${registry.properties.loginServer}/lunair-identity:${imageTag}'
          // At this size, the monthly free allowance covers 200 hours.
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [
            { name: 'ConnectionStrings__DefaultConnection', secretRef: 'database-connection-string' }
            { name: 'OpenIddict__Issuer', value: 'https://${domain}/' }
            { name: 'OpenIddict__SigningCertificate', secretRef: 'signing-certificate' }
            { name: 'OpenIddict__EncryptionCertificate', secretRef: 'encryption-certificate' }
            { name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED', value: 'true' }
          ]
        }
      ]
      scale: {
        // Off outside office hours. Set to 1 at launch to keep it always running.
        minReplicas: 0
        // The database connection limit in identity.bicep depends on this number.
        maxReplicas: 2
        rules: [
          {
            name: 'office-hours'
            custom: {
              type: 'cron'
              metadata: {
                timezone: 'America/Mexico_City'
                start: '0 9 * * 1-5'
                end: '0 18 * * 1-5'
                desiredReplicas: '1'
              }
            }
          }
          {
            // Starts the app when someone opens it outside office hours. Azure also needs this to
            // renew the HTTPS certificate.
            name: 'requests'
            http: { metadata: { concurrentRequests: '50' } }
          }
        ]
      }
    }
  }
}

module certificate 'modules/managed-certificate.bicep' = if (useDomain) {
  name: 'identity-certificate'
  scope: resourceGroup(sharedResourceGroup)
  params: { domain: domain, location: location }
  // Azure only issues certificates for domains that an app already uses.
  dependsOn: [app]
}

output defaultAddress string = app.properties.configuration.ingress.fqdn
output domainVerificationCode string = app.properties.customDomainVerificationId
