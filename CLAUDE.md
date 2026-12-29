# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Lunair's OpenID Connect identity provider: ASP.NET Core Identity and OpenIddict on .NET 11, Razor Pages and PostgreSQL. See `README.md` for setup, client settings and production settings, and `infra/README.md` for Azure.

## Commands

```sh
docker compose up -d                                                  # local PostgreSQL
dotnet run --project src/Lunair.Identity --launch-profile https       # https://localhost:7204
dotnet build Lunair.slnx

# Tests: Docker must be running, because they start their own PostgreSQL container
dotnet test --solution Lunair.slnx
dotnet test --project tests/Lunair.Identity.Tests/Lunair.Identity.Tests.csproj --filter-class "Lunair.Identity.Tests.SignInTests"
dotnet test --project tests/Lunair.Identity.Tests/Lunair.Identity.Tests.csproj --filter-method "*Invalid_emails_are_explained"
node --test tests/Lunair.Identity.Tests/*.test.mjs                    # wwwroot/js/auth.js and conformance/run.mjs

# OpenID conformance suite: README.md, "OpenID conformance tests". Run it after changing sign-in or tokens
node conformance/run.mjs

# Migrations: the app applies them on startup, but only in Development
dotnet tool restore
dotnet ef migrations add <Name> -p src/Lunair.Identity -o Data/Migrations
```

Tests use Microsoft.Testing.Platform (set in `global.json`), so `--filter` doesn't work and the project or solution needs its flag.

To check pages in a browser, use the accounts in `test-accounts.local.md`, if it exists. Git ignores it, so keep local test passwords there.

## Git and pull requests

- Start the name of every new branch with `feature/`, such as `feature/admin-add-users`.
- `gh` is configured for this repository.
- SonarQube Cloud analyzes every pull request to `main`. After you open one or push to it, wait for the checks. If the quality gate fails, fix the issues in the code, push, and check again until it passes. Don't suppress a rule or mark an issue as accepted without asking the user.

```sh
gh pr checks <PR> --watch

# The project is public, so these need no token
sonar="https://sonarcloud.io/api"; key="hector-lunair_Lunair.Identity"
curl -s "$sonar/qualitygates/project_status?projectKey=$key&pullRequest=<PR>"     # which condition failed
curl -s "$sonar/issues/search?componentKeys=$key&pullRequest=<PR>&issueStatuses=OPEN,CONFIRMED"
curl -s "$sonar/hotspots/search?projectKey=$key&pullRequest=<PR>"                 # the gate also needs these reviewed
```

- Merging a change under `src/` to `main` deploys it to production. If it includes a migration, the deployment stops until the database is updated by hand (`infra/README.md`, "Database changes"). The previous version keeps running meanwhile, so migrations must not remove or rename anything it uses.
- Nothing deploys the Bicep files automatically. A new production setting has to be added to `infra/`, deployed by hand and listed in `README.md`.

## Architecture

**Sign-in and tokens.** `Controllers/AuthorizationController.cs` has the OpenID Connect endpoints, except logout, which is `Pages/Connect/Logout.cshtml`. User claims, roles and scopes are read again on each token refresh, so changes reach apps within an hour. Only first-party clients work, because there is no consent page.

**Account pages.** `Areas/Identity` overrides Identity's built-in UI. Many pages replace only the `.cshtml` and still use the library's page model, so the markup must keep the field names that model expects. `AccountPagesTests` checks this. There is no email sender: confirmation links are shown on the page instead.

**Admin area.** Pages in `Areas/Admin/Pages` are thin and call the services in `Administration/`, which hold the rules.
- `AdminArea.cs` protects the whole folder. It requires the `Administrator` role and a two-factor sign-in, and checks the database on every request. `Admin:SkipTwoFactor` drops the two-factor part, only in Development.
- Every change must write an `ActivityLog` entry in the same transaction. `ActivityLog.Record` only adds the entry: the caller saves and commits.
- A new `ActivityAction` also needs a label in `Display.ToLabel` and a filter group in `Activity.cshtml.cs`. Actions are stored by name, so never rename one.
- Changes that could remove the last administrator must take the row lock in `UserAdministration`.
- Forms return a list of `FieldProblem`, shown by `_Problems` and `_Field`. `AdminPageModel.ShowMessage` shows a message after a redirect.

**Layouts.** Sign-in and public pages use `_AuthLayout` with `auth.css`. Admin and account settings use `_AppLayout` with `app.css`.

**Tests.** They run the real app in memory in Development, through HTTP. `IdentityApp` creates users, roles and signed-in administrators, and `Browser` submits forms like a browser. All tests share one database and run in parallel, so use unique data. A test that depends on global state, such as the last administrator, starts its own `IdentityApp`.
