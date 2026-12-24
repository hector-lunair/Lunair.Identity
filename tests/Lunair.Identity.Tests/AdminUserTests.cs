using System.Net;
using Lunair.Identity.Administration;
using Lunair.Identity.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Lunair.Identity.Tests;

public class AdminUserTests(IdentityApp app)
{
    private const string RolesForm = "form[action*=Roles]";
    private const string AddPath = "/Admin/Users/Add";
    private const string DefaultPassword = "Lunair-local-0nly"; // From appsettings.Development.json.

    [Theory]
    [InlineData("status=Active", true, false, false)]
    [InlineData("status=Locked", false, true, false)]
    [InlineData("status=Unconfirmed", false, false, true)]
    [InlineData("twoFactor=true", true, false, false)]
    [InlineData("twoFactor=false", false, true, true)]
    [InlineData("role=none", true, true, true)]
    [InlineData("", true, true, true)]
    public async Task Users_can_be_filtered(string filter, bool showsActive, bool showsLocked, bool showsUnconfirmed)
    {
        // A shared prefix keeps other tests' accounts out of the results.
        var prefix = $"f{Guid.NewGuid():N}"[..12];
        string active = $"{prefix}.active@example.com", locked = $"{prefix}.locked@example.com", unconfirmed = $"{prefix}.new@example.com";
        await app.CreateUserAsync(email: active);
        await app.EnableTwoFactorAsync(active);
        await app.CreateUserAsync(email: locked);
        await app.WithUsersAsync(async users =>
            await users.SetLockoutEndDateAsync((await users.FindByEmailAsync(locked))!, DateTimeOffset.MaxValue));
        await app.CreateUserAsync(confirmed: false, email: unconfirmed);
        var (browser, _, _) = await app.SignInAdministratorAsync();

        var page = await browser.GetAsync($"/Admin/Users?q={prefix.ToUpperInvariant()}&{filter}");

        var expected = new[] { (active, showsActive), (locked, showsLocked), (unconfirmed, showsUnconfirmed) };
        Assert.Equal(expected.Where(e => e.Item2).Select(e => e.Item1),
            page.Document.QuerySelectorAll("tbody th").Select(cell => cell.TextContent.Trim()));
    }

    [Fact]
    public async Task Long_lists_have_pages_that_keep_the_search()
    {
        var prefix = $"p{Guid.NewGuid():N}"[..12];
        for (var i = 1; i <= 11; i++)
        {
            await app.CreateUserAsync(email: $"{prefix}.{i:D2}@example.com");
        }

        var (browser, _, _) = await app.SignInAdministratorAsync();
        var first = await browser.GetAsync($"/Admin/Users?q={prefix}");
        Assert.Contains("1 to 10 of 11 users", first.Body);

        var next = first.Document.QuerySelectorAll(".pages a").Single(a => a.TextContent == "Next").GetAttribute("href")!;
        var second = await browser.GetAsync(next);
        Assert.Contains("11 to 11 of 11 users", second.Body);
        Assert.Contains($"{prefix}.11@example.com", second.Body);

        // Out-of-range pages show the nearest one.
        Assert.Contains("11 to 11 of 11 users", (await browser.GetAsync($"/Admin/Users?q={prefix}&p=99")).Body);
        Assert.Contains("1 to 10 of 11 users", (await browser.GetAsync($"/Admin/Users?q={prefix}&p=-5")).Body);
    }

    [Fact]
    public async Task Search_without_results_says_so_safely()
    {
        var (browser, _, _) = await app.SignInAdministratorAsync();

        var page = await browser.GetAsync("/Admin/Users?q=%3Cscript%3Ealert(1)%3C%2Fscript%3E");

        Assert.Contains("No users match", page.Body);
        Assert.DoesNotContain("<script>alert", page.Body);
    }

    [Fact]
    public async Task Added_user_who_skips_verification_can_sign_in_right_away()
    {
        var email = $"{Guid.NewGuid():N}@example.com";
        var (browser, admin, _) = await app.SignInAdministratorAsync();

        var details = await SubmitAsync(browser, await browser.GetAsync(AddPath),
            values: [("email", $" {email} "), ("skipVerification", "true")]);

        Assert.StartsWith("User added", details.Message);
        Assert.Null(details.Document.QuerySelector("#confirm-link"));
        Assert.DoesNotContain(DefaultPassword, details.Body);
        Assert.Equal("/", (await app.OpenBrowser().SignInAsync(email, DefaultPassword)).Location);
        var entry = Assert.Single(await app.ReadActivityAsync(email));
        Assert.Equal((admin, ActivityAction.UserCreated, "Skipped email verification."), (entry.ActorName, entry.Action, entry.Details));
    }

    [Fact]
    public async Task Added_user_who_needs_verification_signs_in_after_opening_the_link()
    {
        var email = $"{Guid.NewGuid():N}@example.com";
        var (browser, _, _) = await app.SignInAdministratorAsync();

        var details = await SubmitAsync(browser, await browser.GetAsync(AddPath), values: ("email", email));

        Assert.Null((await app.OpenBrowser().SignInAsync(email, DefaultPassword)).Location);
        Assert.Null(Assert.Single(await app.ReadActivityAsync(email)).Details);

        var link = new Uri(details.Document.QuerySelector("#confirm-link")!.GetAttribute("value")!);
        Assert.Equal("https", link.Scheme);
        var confirmed = await app.OpenBrowser().GetAsync(link.PathAndQuery);

        Assert.Equal("Email confirmed", confirmed.Document.QuerySelector("h1")!.TextContent);
        Assert.Equal("/", (await app.OpenBrowser().SignInAsync(email, DefaultPassword)).Location);
        Assert.Null((await OpenUserAsync(browser, email)).Document.QuerySelector("#confirm-link"));
    }

    [Theory]
    [InlineData("", "Enter an email address")]
    [InlineData("not an email", "Enter an email address")]
    [InlineData("o'neil@example.com", "Use only unaccented letters")]
    public async Task Invalid_emails_are_explained(string email, string problem)
    {
        var (browser, _, _) = await app.SignInAdministratorAsync();

        var page = await browser.SubmitAsync(await browser.GetAsync(AddPath), ("email", email), ("skipVerification", "true"));

        Assert.StartsWith(problem, page.Document.QuerySelector("#email-problem")!.TextContent);
        Assert.Equal(email, page.Document.QuerySelector("#email")!.GetAttribute("value") ?? "");
        Assert.NotNull(page.Document.QuerySelector("input[name=skipVerification][checked]"));
    }

    [Fact]
    public async Task Email_with_an_account_cannot_be_added_again()
    {
        var email = await app.CreateUserAsync(confirmed: false);
        var (browser, _, _) = await app.SignInAdministratorAsync();

        var page = await browser.SubmitAsync(await browser.GetAsync(AddPath),
            ("email", email.ToUpperInvariant()), ("skipVerification", "true"));

        Assert.Contains("already has an account", page.Document.QuerySelector("#email-problem")!.TextContent);
        Assert.False(await app.WithUsersAsync(async users => (await users.FindByEmailAsync(email))!.EmailConfirmed));
        Assert.Empty(await app.ReadActivityAsync(email));
    }

    [Theory]
    [InlineData("", "It isn’t set.")]
    [InlineData("weak", "at least 6 characters")]
    public async Task Users_cannot_be_added_without_a_good_default_password(string password, string problem)
    {
        var (_, _, session) = await app.SignInAdministratorAsync();
        await using var misconfigured = app.WithWebHostBuilder(
            builder => builder.UseSetting(UserAdministration.DefaultPasswordSetting, password));
        var browser = IdentityApp.OpenBrowser(misconfigured);
        browser.Client.DefaultRequestHeaders.Add("Cookie", session);

        var page = await browser.GetAsync(AddPath);

        Assert.Contains("Users can’t be added yet", page.Body);
        Assert.Contains(problem, page.Document.QuerySelector(".blank")!.TextContent);
        Assert.Null(page.Document.QuerySelector("main form[method=post]"));
    }

    [Fact]
    public async Task Roles_can_be_assigned_and_removed()
    {
        var role = await app.CreateRoleAsync();
        var email = await app.CreateUserAsync();
        var (browser, admin, _) = await app.SignInAdministratorAsync();
        var details = await OpenUserAsync(browser, email);

        var saved = await SubmitAsync(browser, details, RolesForm, ("roles", role));
        Assert.StartsWith("Roles saved", saved.Message);
        Assert.NotNull(saved.Document.QuerySelector($"input[value='{role}'][checked]"));
        Assert.Equal([role], await GetRolesAsync(email));

        await SubmitAsync(browser, saved, RolesForm, ("roles", null));
        Assert.Empty(await GetRolesAsync(email));

        var entries = await app.ReadActivityAsync(email);
        Assert.Equal([$"Added {role}.", $"Removed {role}."], entries.Select(e => e.Details));
        Assert.All(entries, e => Assert.Equal((admin, ActivityAction.RolesChanged), (e.ActorName, e.Action)));
    }

    [Fact]
    public async Task Saving_unchanged_or_deleted_roles_changes_nothing()
    {
        var email = await app.CreateUserAsync();
        var (browser, _, _) = await app.SignInAdministratorAsync();

        await SubmitAsync(browser, await OpenUserAsync(browser, email), RolesForm, ("roles", "Deleted meanwhile"));

        Assert.Empty(await GetRolesAsync(email));
        Assert.Empty(await app.ReadActivityAsync(email));
    }

    [Fact]
    public async Task Locked_user_cannot_sign_in_until_unlocked()
    {
        var email = await app.CreateUserAsync();
        var (browser, admin, _) = await app.SignInAdministratorAsync();

        var confirm = await browser.GetAsync($"/Admin/Users/Confirm/{await app.GetIdAsync(email)}/Lock");
        Assert.Contains($"Lock {email}?", confirm.Body);
        var locked = await SubmitAsync(browser, confirm);

        Assert.StartsWith("Account locked", locked.Message);
        Assert.EndsWith("/Lockout", (await app.OpenBrowser().SignInAsync(email)).Location);

        var unlocked = await SubmitAsync(browser, locked, "form[action*=Unlock]");
        Assert.StartsWith("Account unlocked", unlocked.Message);
        Assert.Equal("/", (await app.OpenBrowser().SignInAsync(email)).Location);

        Assert.Equal([(admin, ActivityAction.AccountLocked), (admin, ActivityAction.AccountUnlocked)],
            (await app.ReadActivityAsync(email)).Select(e => (e.ActorName, e.Action)));
    }

    [Fact]
    public async Task Resetting_two_factor_removes_the_old_codes()
    {
        var email = await app.CreateUserAsync();
        var (oldKey, _) = await app.EnableTwoFactorAsync(email);
        var (browser, _, _) = await app.SignInAdministratorAsync();

        var details = await SubmitAsync(browser, await browser.GetAsync($"/Admin/Users/Confirm/{await app.GetIdAsync(email)}/ResetTwoFactor"));

        Assert.StartsWith("Two-factor reset", details.Message);
        Assert.Equal("/", (await app.OpenBrowser().SignInAsync(email)).Location);
        await app.WithUsersAsync(async users =>
        {
            var user = (await users.FindByEmailAsync(email))!;
            Assert.NotEqual(oldKey, await users.GetAuthenticatorKeyAsync(user));
            Assert.Equal(0, await users.CountRecoveryCodesAsync(user));
            return user;
        });
    }

    [Fact]
    public async Task Last_administrator_is_protected()
    {
        // Its own app and database, because other tests create administrators.
        await using var solo = new IdentityApp();
        await solo.InitializeAsync();
        var (browser, email, _) = await solo.SignInAdministratorAsync();
        var id = await solo.GetIdAsync(email);
        var lockPath = $"/Admin/Users/Confirm/{id}/Lock";

        // These can't take over: one never confirmed the email and an administrator locked the other.
        foreach (var confirmed in new[] { true, false })
        {
            var other = await solo.CreateUserAsync();
            await solo.GrantAdministratorAsync(other);
            await solo.WithUsersAsync(async users =>
            {
                var user = (await users.FindByEmailAsync(other))!;
                user.EmailConfirmed = confirmed;
                return await users.SetLockoutEndDateAsync(user, confirmed ? DateTimeOffset.MaxValue : null);
            });
        }

        var refused = await SubmitAsync(browser, await browser.GetAsync($"/Admin/Users/Details/{id}"), RolesForm, ("roles", null));
        Assert.StartsWith("You can’t remove the last administrator", refused.Message);
        refused = await SubmitAsync(browser, await browser.GetAsync(lockPath));
        Assert.StartsWith("You can’t lock the last administrator", refused.Message);

        await solo.GrantAdministratorAsync(await solo.CreateUserAsync());
        await browser.SubmitAsync(await browser.GetAsync(lockPath));
        Assert.True(await solo.WithUsersAsync(async users => await users.IsLockedOutAsync((await users.FindByEmailAsync(email))!)));
    }

    [Fact]
    public async Task Administrators_removing_each_other_at_once_leave_one()
    {
        await using var solo = new IdentityApp();
        await solo.InitializeAsync();
        var (first, firstEmail, _) = await solo.SignInAdministratorAsync();
        var (second, secondEmail, _) = await solo.SignInAdministratorAsync();
        var firstPage = await first.GetAsync($"/Admin/Users/Details/{await solo.GetIdAsync(secondEmail)}");
        var secondPage = await second.GetAsync($"/Admin/Users/Details/{await solo.GetIdAsync(firstEmail)}");

        await Task.WhenAll(
            first.SubmitFormAsync(firstPage, RolesForm, ("roles", null)),
            second.SubmitFormAsync(secondPage, RolesForm, ("roles", null)));

        Assert.Single(await solo.WithUsersAsync(users => users.GetUsersInRoleAsync(AdminArea.Role)));
    }

    [Theory]
    [InlineData("/Admin/Users/Details/missing")]
    [InlineData("/Admin/Users/Confirm/missing/Lock")]
    [InlineData("/Admin/Users/Confirm/missing/Delete")]
    public async Task Unknown_users_are_not_found(string path)
    {
        var (browser, _, _) = await app.SignInAdministratorAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(path)).Status);
    }

    [Fact]
    public async Task Sign_ins_are_recorded_and_guessing_cannot_flood_the_log()
    {
        var email = await app.CreateUserAsync();
        await app.OpenBrowser().SignInAsync(email, loginUrl: Browser.LoginPath + "?ReturnUrl=%2Fconnect%2Fauthorize%3Fclient_id%3Dlunair-mobile-dev");
        for (var attempt = 1; attempt <= 8; attempt++)
        {
            await app.OpenBrowser().SignInAsync(email, "wrong");
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var entries = await db.ActivityEntries.Where(e => e.ActorName == email || e.TargetName == email)
            .OrderBy(e => e.Id).ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            [ActivityAction.SignedIn, .. Enumerable.Repeat(ActivityAction.SignInFailed, 5), ActivityAction.AccountLocked],
            entries.Select(e => e.Action));
        Assert.Equal("Lunair mobile (development)", entries[0].TargetName);
        Assert.Equal((ActivityLog.System, email), (entries[^1].ActorName, entries[^1].TargetName));

        var (browser, _, _) = await app.SignInAdministratorAsync();
        var details = await OpenUserAsync(browser, email);
        Assert.Contains("It unlocks by itself", details.Body);
        Assert.Contains("Today, ", details.Document.QuerySelector(".facts")!.TextContent);
    }

    [Fact]
    public async Task Activity_can_be_searched_and_filtered()
    {
        var email = await app.CreateUserAsync();
        await app.OpenBrowser().SignInAsync(email, "wrong");
        await app.OpenBrowser().SignInAsync(email);
        var (browser, _, _) = await app.SignInAdministratorAsync();

        Assert.Equal(["Signed in", "Sign-in failed"], await SearchAsync(""));
        Assert.Equal(["Sign-in failed"], await SearchAsync("&what=FailedSignIns"));
        Assert.Empty(await SearchAsync("&what=RoleChanges"));
        Assert.Empty(await SearchAsync("&to=2020-01-01"));
        Assert.Empty(await SearchAsync("&from=9999-12-31"));
        Assert.Equal(2, (await SearchAsync("&from=2020-01-01&to=9999-12-31")).Count);

        async Task<List<string>> SearchAsync(string filters) =>
            [.. (await browser.GetAsync($"/Admin/Activity?who={email.ToUpperInvariant()}{filters}")).Document
                .QuerySelectorAll("td[data-label=What]").Select(cell => cell.TextContent.Trim())];
    }

    [Theory]
    [InlineData("_", 1)]
    [InlineData("%", 0)]
    [InlineData("\\", 0)]
    public async Task Activity_search_takes_wildcards_literally(string character, int matches)
    {
        var prefix = $"w{Guid.NewGuid():N}"[..12];
        foreach (var separator in new[] { "_", "x" })
        {
            var email = await app.CreateUserAsync(email: $"{prefix}{separator}end@example.com");
            await app.OpenBrowser().SignInAsync(email);
        }

        var (browser, _, _) = await app.SignInAdministratorAsync();
        var page = await browser.GetAsync($"/Admin/Activity?who={prefix}{Uri.EscapeDataString(character)}");

        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Equal(matches, page.Document.QuerySelectorAll("td[data-label=What]").Length);
    }

    [Fact]
    public async Task Admin_home_opens_the_users()
    {
        var (browser, _, _) = await app.SignInAdministratorAsync();

        Assert.Equal("/Admin/Users", (await browser.GetAsync("/Admin")).Location);
    }

    private async Task<PageResponse> OpenUserAsync(Browser browser, string email) =>
        await browser.GetAsync($"/Admin/Users/Details/{await app.GetIdAsync(email)}");

    /// <summary>Submits the form and follows the redirect.</summary>
    private static async Task<PageResponse> SubmitAsync(
        Browser browser, PageResponse page, string form = "form[method=post]", params (string Name, string? Value)[] values) =>
        await browser.GetAsync((await browser.SubmitFormAsync(page, form, values)).Location!);

    private Task<IList<string>> GetRolesAsync(string email) => app.WithUsersAsync(async users =>
        await users.GetRolesAsync((await users.FindByEmailAsync(email))!));
}
