// What the identity provider needs before it can run: its identity, secrets and database.
// Deploy to rg-lunair-identity-prd, after shared.bicep.

param location string = resourceGroup().location

@description('Object ID of the person who adds the certificates to the Key Vault.')
param operatorObjectId string

@description('Each deployment changes the database password to this one, also in the Key Vault.')
@secure()
@minLength(24)
param databasePassword string

param sharedResourceGroup string = 'rg-lunair-shared-prd'

var databaseUser = 'lunair'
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

// B1ms with 32 GB is free for the first 12 months of an Azure free account.
resource postgres 'Microsoft.DBforPostgreSQL/flexibleServers@2025-08-01' = {
  name: 'psql-lunair-identity-prd'
  location: location
  sku: { name: 'Standard_B1ms', tier: 'Burstable' }
  properties: {
    version: '18'
    administratorLogin: databaseUser
    administratorLoginPassword: databasePassword
    storage: { storageSizeGB: 32, autoGrow: 'Disabled' }
    backup: { backupRetentionDays: 7, geoRedundantBackup: 'Disabled' }
    highAvailability: { mode: 'Disabled' }
    // The server has a public address. The firewall below decides who can reach it.
    network: { publicNetworkAccess: 'Enabled' }
  }

  resource database 'databases' = {
    name: 'lunair_identity'
  }

  // This special address means "any service in Azure", including other customers' services.
  // They would still need the password. A private network would close it, at an extra cost.
  resource allowAzure 'firewallRules' = {
    name: 'AllowAzureServices'
    properties: { startIpAddress: '0.0.0.0', endIpAddress: '0.0.0.0' }
    // The server only accepts one change at a time.
    dependsOn: [database]
  }
}

resource connectionString 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'database-connection-string'
  properties: {
    // B1ms allows 35 connections: 2 replicas, doubled while a new version replaces the old one, use up to 32.
    value: 'Host=${postgres.properties.fullyQualifiedDomainName};Database=${postgres::database.name};Username=${databaseUser};Password=${databasePassword};SSL Mode=VerifyFull;Maximum Pool Size=8'
  }
}
