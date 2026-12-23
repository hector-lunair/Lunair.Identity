using Lunair.Identity.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Lunair.Identity.Tests;

public class DataProtectionTests(IdentityApp app)
{
    [Fact]
    public async Task Session_survives_replacing_the_container()
    {
        var signIn = await app.OpenBrowser().SignInAsync(await app.CreateUserAsync());
        var session = Assert.Single(signIn.Cookies, c => c.StartsWith(".AspNetCore.Identity.Application=")).Split(';')[0];

        // Without this check the test could pass by sharing key files on the same machine.
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.True(await db.DataProtectionKeys.AnyAsync(TestContext.Current.CancellationToken));

        await using var replacement = app.WithWebHostBuilder(_ => { });
        var client = replacement.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false
        });
        Assert.DoesNotContain("Logout", await client.GetStringAsync("/", TestContext.Current.CancellationToken));

        client.DefaultRequestHeaders.Add("Cookie", session);
        Assert.Contains("Logout", await client.GetStringAsync("/", TestContext.Current.CancellationToken));
    }
}
