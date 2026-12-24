using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Lunair.Identity.Tests;

public class AdminTests(IdentityApp app)
{
    private const string ActivityPath = "/Admin/Activity";
    private const string AccessDeniedPath = "/Identity/Account/AccessDenied";

    [Fact]
    public async Task Administrator_with_two_factor_gets_in()
    {
        var (browser, _, _) = await app.SignInAdministratorAsync();

        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(ActivityPath)).Status);
    }

    [Fact]
    public async Task Visitor_is_asked_to_sign_in()
    {
        var response = await app.OpenBrowser().GetAsync(ActivityPath);

        Assert.Contains(Browser.LoginPath, response.Location);
    }

    [Fact]
    public async Task User_without_the_role_is_refused()
    {
        var email = await app.CreateUserAsync();
        var (browser, _) = await app.SignInWithTwoFactorAsync(email);

        Assert.Contains("isn’t an administrator", WebUtility.HtmlDecode(await AssertRefusedAsync(browser)));
    }

    [Fact]
    public async Task Administrator_without_two_factor_is_refused()
    {
        var email = await app.CreateUserAsync();
        await app.GrantAdministratorAsync(email);
        var browser = app.OpenBrowser();
        await browser.SignInAsync(email);

        Assert.Contains("Turn on two-factor first", await AssertRefusedAsync(browser));

    }

    [Fact]
    public async Task Two_factor_can_be_skipped_in_development()
    {
        await using var skipping = app.WithWebHostBuilder(
            builder => builder.UseSetting(AdminArea.SkipTwoFactorSetting, "true"));
        var administrator = await app.CreateUserAsync();
        await app.GrantAdministratorAsync(administrator);

        var browser = IdentityApp.OpenBrowser(skipping);
        await browser.SignInAsync(administrator);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(ActivityPath)).Status);

        // It only skips two-factor, not the role.
        browser = IdentityApp.OpenBrowser(skipping);
        await browser.SignInAsync(await app.CreateUserAsync());
        await AssertRefusedAsync(browser);
    }

    [Fact]
    public async Task Two_factor_cannot_be_skipped_in_production()
    {
        await using var production = app.WithWebHostBuilder(builder => builder
            .UseEnvironment("Production")
            .UseSetting("OpenIddict:Issuer", "https://localhost/")
            .UseSetting("OpenIddict:SigningCertificate", CreateCertificate(X509KeyUsageFlags.DigitalSignature))
            .UseSetting("OpenIddict:EncryptionCertificate", CreateCertificate(X509KeyUsageFlags.KeyEncipherment))
            .UseSetting(AdminArea.SkipTwoFactorSetting, "true"));
        var email = await app.CreateUserAsync();
        await app.GrantAdministratorAsync(email);
        var browser = IdentityApp.OpenBrowser(production);
        Assert.Equal("/", (await browser.SignInAsync(email)).Location);

        Assert.Contains("Turn on two-factor first", await AssertRefusedAsync(browser));
        Assert.Equal("Production", production.Services.GetRequiredService<IWebHostEnvironment>().EnvironmentName);
    }

    [Theory]
    [InlineData("remove role")]
    [InlineData("lock")]
    [InlineData("sign out everywhere")]
    [InlineData("turn off two-factor")]
    [InlineData("delete")]
    public async Task Losing_access_takes_effect_immediately(string change)
    {
        var (browser, email, _) = await app.SignInAdministratorAsync();
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(ActivityPath)).Status);

        var result = await app.WithUsersAsync(async users =>
        {
            var user = (await users.FindByEmailAsync(email))!;
            return change switch
            {
                "remove role" => await users.RemoveFromRoleAsync(user, AdminArea.Role),
                "lock" => await users.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue),
                "sign out everywhere" => await users.UpdateSecurityStampAsync(user),
                "turn off two-factor" => await users.SetTwoFactorEnabledAsync(user, false),
                _ => await users.DeleteAsync(user)
            };
        });

        Assert.True(result.Succeeded);
        await AssertRefusedAsync(browser);
    }

    [Fact]
    public async Task Access_survives_the_periodic_session_refresh()
    {
        var (_, _, session) = await app.SignInAdministratorAsync();
        await using var refreshing = app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero)));
        var client = refreshing.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = false
        });

        // Each request refreshes the session, so the second one uses an already refreshed cookie.
        for (var request = 1; request <= 2; request++)
        {
            client.DefaultRequestHeaders.Remove("Cookie");
            client.DefaultRequestHeaders.Add("Cookie", session);
            var response = await PageResponse.ReadAsync(
                await client.GetAsync(ActivityPath, TestContext.Current.CancellationToken));

            Assert.Equal(HttpStatusCode.OK, response.Status);
            session = response.SessionCookie;
        }
    }

    [Fact]
    public void Every_admin_page_is_protected()
    {
        var pages = app.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Where(endpoint => endpoint.Metadata.GetMetadata<PageActionDescriptor>()?.AreaName == AdminArea.Name)
            .ToList();

        Assert.NotEmpty(pages);
        Assert.All(pages, page =>
        {
            Assert.Contains(page.Metadata.GetOrderedMetadata<IAuthorizeData>(), rule => rule.Policy == AdminArea.Policy);
            Assert.Null(page.Metadata.GetMetadata<IAllowAnonymous>());
        });
    }

    [Fact]
    public async Task Granting_the_role_is_logged_once()
    {
        var email = await app.CreateUserAsync();

        var first = await app.GrantAdministratorAsync(email);
        var second = await app.GrantAdministratorAsync(email);

        Assert.Equal(0, first.ExitCode);
        Assert.Contains("is now an administrator", first.Output);
        Assert.Contains("needs two-factor", first.Output);
        Assert.Equal(0, second.ExitCode);
        Assert.Contains("is already an administrator", second.Output);

        var entry = Assert.Single(await app.ReadActivityAsync(email));
        Assert.Equal(ActivityLog.CommandLine, entry.ActorName);
        Assert.Null(entry.ActorId);
        Assert.Equal(ActivityAction.RolesChanged, entry.Action);
        Assert.Equal("Added Administrator.", entry.Details);
    }

    [Fact]
    public async Task Role_is_not_granted_to_an_unconfirmed_or_unknown_account()
    {
        var unconfirmed = await app.CreateUserAsync(confirmed: false);

        var refused = await app.GrantAdministratorAsync(unconfirmed);
        Assert.Equal(1, refused.ExitCode);
        Assert.Contains("isn't confirmed yet", refused.Output);
        Assert.False(await app.WithUsersAsync(async users =>
            await users.IsInRoleAsync((await users.FindByEmailAsync(unconfirmed))!, AdminArea.Role)));
        Assert.Empty(await app.ReadActivityAsync(unconfirmed));

        var unknown = await app.GrantAdministratorAsync("nobody@example.com");
        Assert.Equal(1, unknown.ExitCode);
        Assert.Contains("No account uses", unknown.Output);
    }

    [Fact]
    public async Task Command_without_an_email_explains_its_usage()
    {
        var output = new StringWriter();

        Assert.Equal(1, await GrantAdminCommand.RunAsync(app.Services, [GrantAdminCommand.Name], output));
        Assert.Contains("Usage: grant-admin <email>", output.ToString());
    }

    /// <returns>A base64-encoded PFX, as production expects.</returns>
    private static string CreateCertificate(X509KeyUsageFlags usage)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, critical: true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return Convert.ToBase64String(certificate.Export(X509ContentType.Pfx));
    }

    /// <returns>What the page they are sent to says.</returns>
    private static async Task<string> AssertRefusedAsync(Browser browser)
    {
        var response = await browser.GetAsync(ActivityPath);
        Assert.Contains(AccessDeniedPath, response.Location);
        return (await browser.GetAsync(response.Location!)).Body;
    }
}
