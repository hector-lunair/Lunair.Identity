# Lunair

Backend for Lunair. It currently contains the identity provider. The APIs and the Flutter app will be added later.

| Path | Contents |
|---|---|
| `src/Lunair.Identity` | OpenID Connect server: OpenIddict, ASP.NET Core Identity and the login pages |
| `tests/Lunair.Identity.Tests` | Tests for signing in and the OpenID Connect flow |
| `compose.yaml` | PostgreSQL for local development |

## Run locally

You need the [.NET 11 SDK](https://dotnet.microsoft.com/download) and Docker.

```sh
dotnet dev-certs https --trust   # first time only
docker compose up -d
dotnet run --project src/Lunair.Identity --launch-profile https
```

Open <https://localhost:7204>. In Development, the app applies migrations and registers the local client on startup.

There is no email sender yet, so after you register, the confirmation link is shown on the page.

To stop the database, run `docker compose down`. Adding `-v` also **deletes its data**.

## Run the tests

Docker must be running: the tests start a temporary PostgreSQL container, so they never touch your local database.

```sh
dotnet test --solution Lunair.slnx
node --test tests/Lunair.Identity.Tests/*.test.mjs   # the sign-in pages' script and the conformance runner
```

GitHub Actions also runs them, with a SonarQube Cloud analysis, on pull requests and pushes to `main`.

### OpenID conformance tests

These run the OpenID Foundation's [conformance suite](https://gitlab.com/openid/conformance-suite) against the local app, with the Basic OP plan that is used for certification. They need Docker and Node.js, and take about a minute. They use their own database, so your local one isn't touched.

```sh
docker compose -f conformance/compose.yaml up -d --wait
dotnet run --project src/Lunair.Identity --launch-profile conformance   # keep it running

# In another terminal. Add test names to run only those.
node conformance/run.mjs

docker compose -f conformance/compose.yaml down -v
```

- The command fails if a test is `FAILED` or `INTERRUPTED`. `WARNING` marks something optional or recommended, and `REVIEW` means that a person has to look at the saved page.
- The links open the full log. The suite uses its own certificate, so the browser shows a warning.
- The `conformance` profile sets `Conformance:Enabled`, which adds a user and two clients with public passwords. It only works in Development.
- A local run isn't a certification. For that, the plan has to be run on the Foundation's server and submitted.

## Administration

The Admin area, at `/Admin`, manages users, roles, client apps and scopes, and shows the activity log. It only opens for accounts with the `Administrator` role that signed in with two-factor.

- Locking an account or signing it out everywhere ends its sessions at once, but apps can keep using their current access token until it expires, for up to an hour. Role changes reach apps the same way.
- Changes to client apps and scopes also reach people who are already signed in when the app renews its access, within an hour. New sign-ins use them at once.
- Users added at `/Admin/Users/Add` start with the password in `Users__DefaultPassword`, and nothing forces them to change it. Without that setting, users can't be added there. Locally, it is in `appsettings.Development.json`.
- When adding a user, you can skip email verification. Otherwise, their page shows a confirmation link to send them.
- The last administrator can't be locked or lose the role.
- The activity log keeps email addresses, also after an account is deleted.

To make an existing account an administrator:

1. Create the account and confirm its email.
2. Run the command for your environment:

   ```sh
   # Local
   dotnet run --project src/Lunair.Identity --launch-profile https -- grant-admin you@example.com

   # Production: the container image, with the same settings as the app
   docker run --rm --env-file <settings> <image> grant-admin you@example.com
   ```

3. Turn on two-factor at `/Identity/Account/Manage/TwoFactorAuthentication`, then sign out and sign in again.

To open the Admin area without two-factor while testing locally, start the app with this setting. It only works in Development. An account that has two-factor on is still asked for its code, so use an administrator without it.

```sh
Admin__SkipTwoFactor=true dotnet run --project src/Lunair.Identity --launch-profile https
```

Anyone who can run `grant-admin` can become an administrator, so restrict access to the production settings.

## Connect a client

| Setting | Local value |
|---|---|
| Issuer | `https://localhost:7204/` |
| Discovery | `https://localhost:7204/.well-known/openid-configuration` |
| Client ID | `lunair-mobile-dev` (public client, no secret) |
| Redirect URI | `com.lunair.app.dev:/callback` |
| Post-logout redirect URI | `com.lunair.app.dev:/signed-out` |
| Flow | Authorization code with PKCE (S256) |
| Scopes | `openid profile email roles offline_access` |

- Request `offline_access` to get a refresh token.
- Access tokens are signed JWTs, so APIs can validate them with the standard `JwtBearer` handler.
- Only first-party clients are supported, because there is no consent page.

Register other apps at `/Admin/Apps`. Addresses on `localhost` are only accepted in Development.

### Protect an API

1. At `/Admin/Scopes`, add a scope such as `orders.read` and list the APIs that accept it, such as `lunair-orders-api`. OpenIddict has no separate record for an API: the scope holds its name.
2. At `/Admin/Apps`, allow the scope in each app that needs it, and make the app request it.
3. In the API, check both the audience and the scope:

   ```csharp
   builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
       .AddJwtBearer(options =>
       {
           options.Authority = "https://localhost:7204/";
           options.Audience = "lunair-orders-api";
           options.MapInboundClaims = false;
       });

   // The token lists its scopes in one claim, separated by spaces.
   builder.Services.AddAuthorizationBuilder().AddPolicy("orders.read", policy => policy
       .RequireAssertion(context => context.User.FindFirst("scope")?.Value.Split(' ').Contains("orders.read") is true));
   ```

The local client is defined in `src/Lunair.Identity/Data/DevelopmentSeeder.cs`. It is only created if missing, so to apply changes to it, delete its row or reset the local database.

## Database migrations

```sh
dotnet tool restore
dotnet ef migrations add <Name> -p src/Lunair.Identity -o Data/Migrations
```

Restart the app to apply the migration locally.

## Production

The app does not migrate the production database itself. Generate a script and run it before deploying a release that changes the schema:

```sh
dotnet ef migrations script --idempotent -p src/Lunair.Identity -o migrate.sql
```

Required settings:

| Setting | Value |
|---|---|
| `ConnectionStrings__DefaultConnection` | PostgreSQL connection string |
| `OpenIddict__Issuer` | Public URL, such as `https://identity.example.com/`. Changing it later invalidates issued tokens. |
| `OpenIddict__SigningCertificate` | Base64-encoded PFX without a password |
| `OpenIddict__EncryptionCertificate` | Base64-encoded PFX without a password |
| `Users__DefaultPassword` | First password of the users that administrators add. Only needed to add users. |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true` when HTTPS ends at a proxy, as in Azure App Service and Container Apps |

Keep the connection string, certificates and default password in Key Vault, never in this repository. Use two different certificates.

The Azure resources and the steps to deploy them are in [`infra`](infra/README.md).

### Container image

Build from the repository root. Azure runs `linux/amd64`, so set the platform when building on an Apple silicon Mac:

```sh
docker build --platform linux/amd64 -f src/Lunair.Identity/Dockerfile -t lunair-identity .
```

- The container listens for HTTP on port 8080 and runs as a non-root user. HTTPS must end at the proxy in front of it.
- No settings or secrets are in the image. Pass the settings above as environment variables.
- The image has no shell, so `docker exec ... sh` doesn't work.
- Containers can be replaced or run side by side without signing people out: the keys that protect the sign-in cookies are in the `DataProtectionKeys` table. They are not encrypted there, so restrict access to the database and its backups.
- Rebuild regularly to pick up .NET and Ubuntu security updates, adding `--pull` to get the latest base images.

### Deploying

When a change to the app reaches `main`, the `Build and deploy` workflow runs the tests, pushes the image to the `crlunairprd` registry and deploys it to https://identity.lunair.mx. It stops before deploying if the version has new migrations: see [Database changes](infra/README.md#database-changes). Tags combine the commit and the run number, such as `lunair-identity:7e218eb01234-5`. Run the workflow by hand to rebuild with the latest security updates.

GitHub signs in to Azure as the managed identity `id-lunair-github-prd`, which only trusts this repository's `main` branch. It can only push and pull images, and view and update the app. There is no password to store or renew. The workflow reads these repository variables, which aren't secrets: `AZURE_CLIENT_ID`, `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID`.

### Before going live

- [ ] Add an email sender. Without one, anyone can confirm an address they don't own.
- [ ] Register the production `lunair-mobile` client.
