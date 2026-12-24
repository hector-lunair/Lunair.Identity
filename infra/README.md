# Azure infrastructure

| File | Resource group | Creates |
|---|---|---|
| `shared.bicep` | `rg-lunair-shared-prd` | Container Apps environment and logs, shared with the future APIs |
| `identity.bicep` | `rg-lunair-identity-prd` | Managed identity, Key Vault and the app's access to the database |
| `identity-app.bicep` | `rg-lunair-identity-prd` | The container app, its schedule, its domain and GitHub's permission to update it |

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

2. Create the shared resources, then the Key Vault. The second command asks for the current password of the database user `lunair`, and for the default password of the users that administrators add:

   ```sh
   az deployment group create -g rg-lunair-shared-prd -f infra/shared.bicep
   az deployment group create -g rg-lunair-identity-prd -f infra/identity.bicep \
     -p operatorObjectId="$(az ad signed-in-user show --query id -o tsv)"
   ```

   If you change the database password later, run the second command again with the new one and restart the app.

   To change only the default password, save it in the Key Vault. It needs at least 6 characters, with an uppercase letter, a lowercase letter, a number and a symbol. In zsh:

   ```sh
   {
     read -rs "pw?New default password: "; echo
     az keyvault secret set --vault-name kv-lunair-identity-prd \
       --name default-user-password --value="$pw" --output none
     unset pw
   }
   ```

   Azure can take up to 30 minutes to give it to the app, even if you restart it. It only applies to users added after that.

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

## New versions

After each merge that changes the app, the `Build and deploy` workflow tests it, pushes its image and runs `deploy-app.sh`. The current version keeps working until the new one is ready, and stays if the new one doesn't start.

To go back to an earlier version, run the script yourself with one of the registry's tags. The next merge deploys the newest version again.

```sh
az acr repository show-tags -n crlunairprd --repository lunair-identity --orderby time_desc
infra/deploy-app.sh <tag>
```

### Database changes

A version with new migrations isn't deployed until you say the database is ready, so the workflow stops with an error:

1. Apply the migrations as in step 4 of the first deployment. The current version keeps running meanwhile, so new migrations must not remove or rename anything it uses.
2. In GitHub, open **Actions → Build and deploy → Run workflow** and select the option that says the database already has the changes.

## Infrastructure changes

Nothing deploys the Bicep files automatically. To see what a deployment would change, replace `create` with `what-if`.

When you deploy `identity-app.bicep` again, use `useDomain=true` and the tag that is running, or you'd disconnect the domain or change the version:

```sh
az containerapp show -g rg-lunair-identity-prd -n ca-lunair-identity-prd \
  --query 'properties.template.containers[0].image' -o tsv
```
