using System.Net;
using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Lunair.Identity.Tests;

public class AdminTests(IdentityApp app)
{
    private const string ActivityPath = "/Admin/Activity";
    private const string AccessDeniedPath = "/Identity/Account/AccessDenied";

    [Fact]
    public async Task Administrator_with_two_factor_gets_in()
    {
        var (browser, _, _) = await SignInAdministratorAsync();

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
        var (browser, _) = await SignInWithTwoFactorAsync(email);

        await AssertRefusedAsync(browser);
    }

    [Fact]
    public async Task Administrator_without_two_factor_is_refused()
    {
        var email = await app.CreateUserAsync();
        await GrantAsync(email);
        var browser = app.OpenBrowser();
        await browser.SignInAsync(email);

        await AssertRefusedAsync(browser);

        // Turning it on isn't enough: this session never proved it.
        await app.WithUsersAsync(async users =>
            await users.SetTwoFactorEnabledAsync((await users.FindByEmailAsync(email))!, true));
        await AssertRefusedAsync(browser);
    }

    [Theory]
    [InlineData("remove role")]
    [InlineData("lock")]
    [InlineData("sign out everywhere")]
    [InlineData("turn off two-factor")]
    [InlineData("delete")]
    public async Task Losing_access_takes_effect_immediately(string change)
    {
        var (browser, email, _) = await SignInAdministratorAsync();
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
        var (_, _, session) = await SignInAdministratorAsync();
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
            session = SessionCookie(response);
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

        var first = await GrantAsync(email);
        var second = await GrantAsync(email);

        Assert.Equal(0, first.ExitCode);
        Assert.Contains("is now an administrator", first.Output);
        Assert.Contains("needs two-factor", first.Output);
        Assert.Equal(0, second.ExitCode);
        Assert.Contains("is already an administrator", second.Output);

        var entry = Assert.Single(await ReadEntriesAsync(email));
        Assert.Equal(ActivityLog.CommandLine, entry.ActorName);
        Assert.Null(entry.ActorId);
        Assert.Equal(ActivityAction.RoleAssigned, entry.Action);
        Assert.Equal(AdminArea.Role, entry.Details);
    }

    [Fact]
    public async Task Role_is_not_granted_to_an_unconfirmed_or_unknown_account()
    {
        var unconfirmed = await app.CreateUserAsync(confirmed: false);

        var refused = await GrantAsync(unconfirmed);
        Assert.Equal(1, refused.ExitCode);
        Assert.Contains("isn't confirmed yet", refused.Output);
        Assert.False(await app.WithUsersAsync(async users =>
            await users.IsInRoleAsync((await users.FindByEmailAsync(unconfirmed))!, AdminArea.Role)));
        Assert.Empty(await ReadEntriesAsync(unconfirmed));

        var unknown = await GrantAsync("nobody@example.com");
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

    [Fact]
    public async Task Activity_log_shows_the_newest_first_and_names_the_administrator()
    {
        var (browser, email, _) = await SignInAdministratorAsync();
        var target = new ApplicationUser { Email = $"{Guid.NewGuid():N}@example.com" };
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var principal = await scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>()
                .CreateUserPrincipalAsync((await scope.ServiceProvider
                    .GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email))!);
            var log = scope.ServiceProvider.GetRequiredService<ActivityLog>();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            for (var i = 1; i <= 51; i++)
            {
                log.Record(principal, ActivityAction.RoleAssigned, target, $"<b>change {i:D2}</b>");
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }
        }

        var newest = await browser.GetAsync(ActivityPath);
        var older = await browser.GetAsync(newest.Document.QuerySelector("main a[href*=before]")!.GetAttribute("href")!);

        // Other tests add entries too, so only look at this test's own.
        var shown = Rows(newest).Concat(Rows(older)).ToList();
        Assert.Equal(Enumerable.Range(1, 51).Reverse().Select(i => $"<b>change {i:D2}</b>"), shown.Select(row => row[4]));
        Assert.All(shown, row => Assert.Equal(email, row[1]));
        Assert.Contains(shown[^1], Rows(older));

        List<string[]> Rows(PageResponse page) => [.. page.Document.QuerySelectorAll("tbody tr")
            .Select(row => row.QuerySelectorAll("td").Select(cell => cell.TextContent).ToArray())
            .Where(cells => cells[3] == target.Email)];
    }

    private static async Task AssertRefusedAsync(Browser browser) =>
        Assert.Contains(AccessDeniedPath, (await browser.GetAsync(ActivityPath)).Location);

    private static string SessionCookie(PageResponse response) =>
        Assert.Single(response.Cookies, c => c.StartsWith(".AspNetCore.Identity.Application=")).Split(';')[0];

    private async Task<(Browser Browser, string Email, string Session)> SignInAdministratorAsync()
    {
        var email = await app.CreateUserAsync();
        await GrantAsync(email);
        var (browser, session) = await SignInWithTwoFactorAsync(email);
        return (browser, email, session);
    }

    private async Task<(Browser Browser, string Session)> SignInWithTwoFactorAsync(string email)
    {
        var (key, _) = await app.EnableTwoFactorAsync(email);
        var browser = app.OpenBrowser();
        var codePage = await browser.GetAsync((await browser.SignInAsync(email)).Location!);
        var response = await browser.SubmitAsync(codePage, ("Code", TwoFactorTests.CreateCode(key)));
        return (browser, SessionCookie(response));
    }

    private async Task<(int ExitCode, string Output)> GrantAsync(string email)
    {
        var output = new StringWriter();
        var exitCode = await GrantAdminCommand.RunAsync(app.Services, [GrantAdminCommand.Name, email], output);
        return (exitCode, output.ToString());
    }

    private async Task<List<ActivityEntry>> ReadEntriesAsync(string targetName)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().ActivityEntries
            .Where(entry => entry.TargetName == targetName)
            .ToListAsync(TestContext.Current.CancellationToken);
    }
}
