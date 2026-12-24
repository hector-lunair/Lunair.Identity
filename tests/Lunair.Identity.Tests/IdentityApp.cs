using System.Security.Claims;
using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Lunair.Identity.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(IdentityApp))]

namespace Lunair.Identity.Tests;

/// <summary>Runs the app in memory, in Development, against a temporary PostgreSQL container shared by all tests.</summary>
public sealed class IdentityApp : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string Password = "Passw0rd!x";

    private readonly PostgreSqlContainer database = new PostgreSqlBuilder("postgres:18-alpine").Build();

    public async ValueTask InitializeAsync()
    {
        await database.StartAsync();
        _ = Server; // Starts the app once, before tests run in parallel.
        await CreateRoleAsync(AdminArea.Role); // Here for the same reason.
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await database.DisposeAsync();
    }

    public Browser OpenBrowser() => OpenBrowser(this);

    public static Browser OpenBrowser(WebApplicationFactory<Program> app) => new(app.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    }));

    /// <summary>Creates an account with a unique email, so tests can't affect each other.</summary>
    public Task<string> CreateUserAsync(bool confirmed = true, string? email = null) => WithUsersAsync(async users =>
    {
        email ??= $"{Guid.NewGuid():N}@example.com";
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = confirmed };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        return email;
    });

    public Task<(string Key, string[] RecoveryCodes)> EnableTwoFactorAsync(string email) => WithUsersAsync(async users =>
    {
        var user = (await users.FindByEmailAsync(email))!;
        await users.ResetAuthenticatorKeyAsync(user);
        await users.SetTwoFactorEnabledAsync(user, true);
        var codes = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 3);
        return ((await users.GetAuthenticatorKeyAsync(user))!, codes!.ToArray());
    });

    public async Task<T> WithUsersAsync<T>(Func<UserManager<ApplicationUser>, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());
    }

    public Task<string> GetIdAsync(string email) =>
        WithUsersAsync(async users => (await users.FindByEmailAsync(email))!.Id);

    /// <returns>The name of a new role.</returns>
    public async Task<string> CreateRoleAsync(string? name = null)
    {
        await using var scope = Services.CreateAsyncScope();
        var role = new IdentityRole(name ?? $"Role {Guid.NewGuid():N}");
        Assert.True((await scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>().CreateAsync(role)).Succeeded);
        return role.Name!;
    }

    /// <summary>Registers an app like the local mobile one, allowed to ask for the given scopes.</summary>
    /// <returns>Its client ID, which is also its name.</returns>
    public async Task<string> CreateClientAppAsync(params string[] scopes)
    {
        await using var scope = Services.CreateAsyncScope();
        var clientId = $"app-{Guid.NewGuid():N}";
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<ClientAppAdministration>().CreateAsync(new ClaimsPrincipal(),
            new ClientAppForm
            {
                Name = clientId, ClientId = clientId, RedirectAddresses = OpenIdConnectTests.RedirectUri, Scopes = [.. scopes]
            }));
        return clientId;
    }

    /// <returns>The scope's name.</returns>
    public async Task<string> CreateScopeAsync(string api)
    {
        await using var scope = Services.CreateAsyncScope();
        var value = $"scope-{Guid.NewGuid():N}";
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<ScopeAdministration>().CreateAsync(new ClaimsPrincipal(),
            new ScopeForm { Name = value, Value = value, Apis = api }));
        return value;
    }

    /// <returns>What was done to the account, oldest first.</returns>
    public async Task<List<ActivityEntry>> ReadActivityAsync(string targetName)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ActivityEntries
            .Where(entry => entry.TargetName == targetName)
            .OrderBy(entry => entry.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    public async Task<(int ExitCode, string Output)> GrantAdministratorAsync(string email)
    {
        var output = new StringWriter();
        var exitCode = await GrantAdminCommand.RunAsync(Services, [GrantAdminCommand.Name, email], output);
        return (exitCode, output.ToString());
    }

    public async Task<(Browser Browser, string Email, string Session)> SignInAdministratorAsync()
    {
        var email = await CreateUserAsync();
        await GrantAdministratorAsync(email);
        var (browser, session) = await SignInWithTwoFactorAsync(email);
        return (browser, email, session);
    }

    public async Task<(Browser Browser, string Session)> SignInWithTwoFactorAsync(string email)
    {
        var (key, _) = await EnableTwoFactorAsync(email);
        var browser = OpenBrowser();
        var codePage = await browser.GetAsync((await browser.SignInAsync(email)).Location!);
        var response = await browser.SubmitAsync(codePage, ("Code", TwoFactorTests.CreateCode(key)));
        return (browser, response.SessionCookie);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:DefaultConnection", database.GetConnectionString());
        builder.UseSetting(AdminArea.SkipTwoFactorSetting, "false"); // Even if it is on for this computer.
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
    }
}
