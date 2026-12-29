using System.Security.Cryptography.X509Certificates;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;

namespace Lunair.Identity.Tests;

public class ConformanceTests
{
    /// <summary>Their passwords are public, so they must never exist in production.</summary>
    [Fact]
    public async Task Conformance_clients_only_exist_when_enabled_in_development()
    {
        // Its own database, because the clients stay in it.
        await using var app = new IdentityApp();
        await app.InitializeAsync();
        Assert.False(await HasClientsAsync(app));

        await using var production = app.WithWebHostBuilder(builder => builder
            .UseEnvironment("Production")
            .UseSetting("OpenIddict:Issuer", "https://localhost/")
            .UseSetting("OpenIddict:SigningCertificate", AdminTests.CreateCertificate(X509KeyUsageFlags.DigitalSignature))
            .UseSetting("OpenIddict:EncryptionCertificate", AdminTests.CreateCertificate(X509KeyUsageFlags.KeyEncipherment))
            .UseSetting(ConformanceSeeder.EnabledSetting, "true"));
        Assert.False(await HasClientsAsync(production));

        await using var enabled = app.WithWebHostBuilder(builder => builder.UseSetting(ConformanceSeeder.EnabledSetting, "true"));
        Assert.True(await HasClientsAsync(enabled));
        Assert.Equal("/", (await IdentityApp.OpenBrowser(enabled)
            .SignInAsync(ConformanceSeeder.Email, "Conformance-l0cal")).Location);
    }

    private static async Task<bool> HasClientsAsync(WebApplicationFactory<Program> app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>()
            .FindByClientIdAsync(ConformanceSeeder.ClientIds[0]) is not null;
    }
}
