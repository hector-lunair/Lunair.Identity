// What the identity provider needs before it can run: its identity, its secrets and access to its
// database. Deploy to rg-lunair-identity-prd, after shared.bicep.

param location string = resourceGroup().location

@description('Object ID of the person who adds the certificates to the Key Vault.')
param operatorObjectId string

@description('Current password of the database user. It is saved in the Key Vault and never changed.')
@secure()
param databasePassword string

@description('First password of the users that administrators add. At least 6 characters, with an uppercase letter, a lowercase letter, a number and a symbol.')
@secure()
@minLength(6)
param defaultUserPassword string

param sharedResourceGroup string = 'rg-lunair-shared-prd'

var roles = {
  secretsUser: '4633458b-17de-408a-b874-0445c86b69e6'
  secretsOfficer: 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7'
}

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-lunair-identity-prd'
  location: location
}

module pullImages 'modules/acr-pull.bicep' = {
  name: 'identity-acr-pull'
  scope: resourceGroup(sharedResourceGroup)
  params: { principalId: identity.properties.principalId }
}

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: 'kv-lunair-identity-prd'
  location: location
  properties: {
    tenantId: tenant().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    // Losing the certificates invalidates every token, so nobody can erase them for good.
    // Once on, this can't be turned off.
    enablePurgeProtection: true
  }
}

resource appReadsSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, identity.id, roles.secretsUser)
  scope: vault
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.secretsUser)
  }
}

resource operatorWritesSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, operatorObjectId, roles.secretsOfficer)
  scope: vault
  properties: {
    principalId: operatorObjectId
    principalType: 'User'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.secretsOfficer)
  }
}

// The server was created in the portal, so this only adds the firewall rule to it.
resource postgres 'Microsoft.DBforPostgreSQL/flexibleServers@2025-08-01' existing = {
  name: 'lunair-identity'

  resource database 'databases' existing = {
    name: 'identity'
  }

  // This special address means "any service in Azure", including other customers' services.
  // They would still need the password. A private endpoint would close it, at an extra cost.
  resource allowAzure 'firewallRules' = {
    name: 'AllowAzureServices'
    properties: { startIpAddress: '0.0.0.0', endIpAddress: '0.0.0.0' }
  }
}

resource connectionString 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'database-connection-string'
  properties: {
    // The quotes allow any character in the password.
    // B1ms allows 35 connections: 2 replicas, doubled while a new version replaces the old one, use up to 32.
    value: 'Host=${postgres.properties.fullyQualifiedDomainName};Database=${postgres::database.name};Username=${postgres.properties.administratorLogin};Password=\'${replace(databasePassword, '\'', '\'\'')}\';SSL Mode=VerifyFull;Maximum Pool Size=8'
  }
}

resource defaultPassword 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'default-user-password'
  properties: { value: defaultUserPassword }
}
