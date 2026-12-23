// Free HTTPS certificate for an app's own domain. Azure renews it.

param domain string
param location string

resource environment 'Microsoft.App/managedEnvironments@2025-07-01' existing = {
  name: 'cae-lunair-prd'

  resource certificate 'managedCertificates' = {
    name: replace(domain, '.', '-')
    location: location
    properties: {
      subjectName: domain
      domainControlValidation: 'CNAME'
    }
  }
}
