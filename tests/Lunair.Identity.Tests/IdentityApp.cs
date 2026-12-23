using Lunair.Identity.Data;
using Lunair.Identity.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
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
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await database.DisposeAsync();
    }

    public Browser OpenBrowser() => new(CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    }));

    /// <summary>Creates an account with a unique email, so tests can't affect each other.</summary>
    public Task<string> CreateUserAsync(bool confirmed = true) => WithUsersAsync(async users =>
    {
        var email = $"{Guid.NewGuid():N}@example.com";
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

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:DefaultConnection", database.GetConnectionString());
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
    }
}
