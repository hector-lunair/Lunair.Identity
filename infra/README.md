# Azure infrastructure

| File | Resource group | Creates |
|---|---|---|
| `shared.bicep` | `rg-lunair-shared-prd` | Container Apps environment and logs, shared with the future APIs |
| `identity.bicep` | `rg-lunair-identity-prd` | Managed identity, Key Vault and the app's access to the database |
| `identity-app.bicep` | `rg-lunair-identity-prd` | The container app, its schedule and its domain |

The `crlunairprd` registry, GitHub's identity and the `lunair-identity` PostgreSQL server already exist and aren't managed here.

The app runs Monday to Friday, 9:00 to 18:00, Mexico City time. Outside those hours, a request starts it, and it stops about 5 minutes after the last one.

## First deployment

Run everything from the repository root, signed in with `az login`.

1. Turn on the Azure services:

   ```sh
   for service in App OperationalInsights KeyVault; do
     az provider register --namespace Microsoft.$service --wait
   done
   ```

2. Create the shared resources, then the Key Vault. The second command asks for the current password of the database user `lunair`:

   ```sh
   az deployment group create -g rg-lunair-shared-prd -f infra/shared.bicep
   az deployment group create -g rg-lunair-identity-prd -f infra/identity.bicep \
     -p operatorObjectId="$(az ad signed-in-user show --query id -o tsv)"
   ```

   If you change the database password later, run the second command again with the new one and restart the app.

3. Create the token certificates. Access to the Key Vault can take a few minutes to start working:

   ```sh
   infra/create-certificates.sh kv-lunair-identity-prd
   ```

   They expire after two years. Replace them before then.

4. Create the database tables. This lets your computer through the firewall for as long as it takes, needs Docker, and asks for the database password:

   ```sh
   dotnet ef migrations script --idempotent -p src/Lunair.Identity -o migrate.sql
   ip=$(curl -s https://api.ipify.org)
   az postgres flexible-server firewall-rule create -g rg-lunair-identity-prd \
     --server-name lunair-identity --name migration --start-ip-address $ip --end-ip-address $ip
   docker run --rm -it -v "$PWD/migrate.sql:/migrate.sql:ro" postgres:18-alpine \
     psql -v ON_ERROR_STOP=1 -q -f /migrate.sql \
     "host=lunair-identity.postgres.database.azure.com dbname=identity user=lunair sslmode=require"
   rm migrate.sql
   az postgres flexible-server firewall-rule delete -g rg-lunair-identity-prd \
     --server-name lunair-identity --name migration --yes
   ```

5. Create the app without its domain. Use a tag from the registry:

   ```sh
   az deployment group create -g rg-lunair-identity-prd -f infra/identity-app.bicep \
     -p imageTag=<tag> useDomain=false --query properties.outputs
   ```

6. In GoDaddy, open **DNS** for `lunair.mx` and add these two records, using the values that the previous step printed:

   | Type | Name | Value |
   |---|---|---|
   | CNAME | `identity` | `defaultAddress` |
   | TXT | `asuid.identity` | `domainVerificationCode` |

7. Once `dig +short identity.lunair.mx` shows the address, connect the domain. The HTTPS certificate can take several minutes:

   ```sh
   az deployment group create -g rg-lunair-identity-prd -f infra/identity-app.bicep \
     -p imageTag=<tag> useDomain=true
   ```

Keep both DNS records: Azure needs them to renew the HTTPS certificate.

## Later changes

To see what a deployment would change, replace `create` with `what-if`. When you deploy `identity-app.bicep` again, use the tag that is running and `useDomain=true`, or you'd go back to an older version or disconnect the domain.
