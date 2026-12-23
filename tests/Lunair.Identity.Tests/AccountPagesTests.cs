using System.Net;
using System.Text;
using Lunair.Identity.Administration;
using Microsoft.AspNetCore.WebUtilities;

namespace Lunair.Identity.Tests;

/// <summary>The markup of Identity's built-in pages is replaced here, so these check that it still fits their logic.</summary>
public class AccountPagesTests(IdentityApp app)
{
    private const string Account = "/Identity/Account";
    private const string NewPassword = "An0ther!password";

    [Theory]
    [InlineData("/")]
    [InlineData("/Privacy")]
    [InlineData("/Error")]
    [InlineData("/connect/logout")]
    [InlineData($"{Account}/Register")]
    [InlineData($"{Account}/ForgotPassword")]
    [InlineData($"{Account}/ForgotPasswordConfirmation")]
    [InlineData($"{Account}/ResendEmailConfirmation")]
    [InlineData($"{Account}/ResetPassword?code=eA")]
    [InlineData($"{Account}/ResetPasswordConfirmation")]
    [InlineData($"{Account}/Logout")]
    [InlineData($"{Account}/Lockout")]
    public async Task Public_pages_have_the_lunair_look(string path) => AssertLook(await app.OpenBrowser().GetAsync(path));

    [Theory]
    [InlineData("/")]
    [InlineData($"{Account}/Logout")]
    [InlineData($"{Account}/Manage")]
    [InlineData($"{Account}/Manage/Email")]
    [InlineData($"{Account}/Manage/ChangePassword")]
    [InlineData($"{Account}/Manage/TwoFactorAuthentication")]
    [InlineData($"{Account}/Manage/EnableAuthenticator")]
    [InlineData($"{Account}/Manage/ResetAuthenticator")]
    [InlineData($"{Account}/Manage/PersonalData")]
    [InlineData($"{Account}/Manage/DeletePersonalData")]
    [InlineData($"{Account}/Manage/ExternalLogins")]
    public async Task Pages_for_signed_in_users_have_the_lunair_look(string path)
    {
        var (browser, _) = await SignInAsync();

        AssertLook(await browser.GetAsync(path));
    }

    [Fact]
    public async Task New_user_can_create_an_account_and_continue_to_the_app()
    {
        var email = $"{Guid.NewGuid():N}@example.com";
        var browser = app.OpenBrowser();

        var form = await browser.GetAsync($"{Account}/Register?returnUrl=%2FPrivacy");
        var confirmation = await browser.GetAsync((await browser.SubmitAsync(form, ("Input.Email", email),
            ("Input.Password", NewPassword), ("Input.ConfirmPassword", NewPassword))).Location!);
        AssertLook(confirmation);
        var confirmed = await browser.GetAsync(new Uri(LinkIn(confirmation, "#confirm-link")).PathAndQuery);

        Assert.Equal("Email confirmed", confirmed.Document.QuerySelector("h1")!.TextContent);
        Assert.Equal("/Privacy", (await browser.SignInAsync(email, NewPassword, LinkIn(confirmed, "a.button"))).Location);
        Assert.Null((await browser.GetAsync($"{Account}/Manage")).Message); // The confirmation isn't shown again.
    }

    [Fact]
    public async Task Registration_explains_problems_and_keeps_the_email()
    {
        var browser = app.OpenBrowser();
        var form = await browser.GetAsync($"{Account}/Register");

        var mismatch = await browser.SubmitAsync(form, ("Input.Email", "someone@example.com"),
            ("Input.Password", NewPassword), ("Input.ConfirmPassword", "different"));
        Assert.Contains("do not match", mismatch.Document.QuerySelector("#Input_ConfirmPassword-problem")!.TextContent);
        Assert.Equal("someone@example.com", mismatch.Document.QuerySelector("#Input_Email")!.GetAttribute("value"));
        Assert.DoesNotContain(NewPassword, mismatch.Body);

        var weak = await browser.SubmitAsync(form, ("Input.Email", "someone@example.com"),
            ("Input.Password", "password"), ("Input.ConfirmPassword", "password"));
        Assert.Contains("uppercase", weak.Document.QuerySelector(".problem")!.TextContent);
    }

    [Theory]
    [InlineData($"{Account}/ConfirmEmail?userId=ID&code=eA", "That link didn’t work")]
    [InlineData($"{Account}/ConfirmEmailChange?userId=ID&email=new@example.com&code=eA", "Your email wasn’t changed")]
    public async Task Bad_links_are_explained(string path, string title)
    {
        var id = await app.GetIdAsync(await app.CreateUserAsync());

        var page = await app.OpenBrowser().GetAsync(path.Replace("ID", id));

        AssertLook(page);
        Assert.Equal(title, page.Document.QuerySelector("h1")!.TextContent);
    }

    [Fact]
    public async Task Forgotten_password_can_be_reset()
    {
        var email = await app.CreateUserAsync();
        var browser = app.OpenBrowser();
        var response = await browser.SubmitAsync(await browser.GetAsync($"{Account}/ForgotPassword"), ("Input.Email", email));
        Assert.Contains("ForgotPasswordConfirmation", response.Location);

        // The link would arrive by email.
        var code = await app.WithUsersAsync(async users =>
            await users.GeneratePasswordResetTokenAsync((await users.FindByEmailAsync(email))!));
        var form = await browser.GetAsync($"{Account}/ResetPassword?code={WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(code))}");
        response = await browser.SubmitAsync(form, ("Input.Email", email),
            ("Input.Password", NewPassword), ("Input.ConfirmPassword", NewPassword));

        Assert.Contains("ResetPasswordConfirmation", response.Location);
        Assert.Equal("/", (await app.OpenBrowser().SignInAsync(email, NewPassword)).Location);
    }

    [Fact]
    public async Task Resending_the_confirmation_gives_the_same_answer_for_every_address()
    {
        var browser = app.OpenBrowser();
        var form = await browser.GetAsync($"{Account}/ResendEmailConfirmation");
        Assert.Null(form.Document.QuerySelector(".notice"));

        var known = await browser.SubmitAsync(form, ("Input.Email", await app.CreateUserAsync(confirmed: false)));
        var unknown = await browser.SubmitAsync(form, ("Input.Email", "nobody@example.com"));

        Assert.NotNull(known.Document.QuerySelector(".notice"));
        Assert.Equal(known.Document.QuerySelector(".notice")!.TextContent, unknown.Document.QuerySelector(".notice")?.TextContent);
        Assert.Equal(known.Document.QuerySelectorAll(".err, .problem").Length, unknown.Document.QuerySelectorAll(".err, .problem").Length);
    }

    [Fact]
    public async Task Profile_email_and_password_can_be_changed()
    {
        var (browser, email) = await SignInAsync();

        var profile = await SaveAsync("", "form", ("Input.PhoneNumber", "+52 55 1234 5678"));
        Assert.Contains("updated", profile.Message);
        Assert.Equal("+52 55 1234 5678", profile.Document.QuerySelector("#Input_PhoneNumber")!.GetAttribute("value"));

        var page = await browser.GetAsync($"{Account}/Manage/Email");
        var handler = page.Document.QuerySelector("button[formaction*=ChangeEmail]")!.GetAttribute("formaction")!;
        var form = page.Document.QuerySelector("main form")!;
        form.SetAttribute("action", handler);
        var changed = await browser.GetAsync((await browser.SubmitAsync(page, ("Input.NewEmail", "new@example.com"))).Location!);
        Assert.Contains("Confirmation link", changed.Message);

        page = await browser.GetAsync($"{Account}/Manage/ChangePassword");
        var wrong = await browser.SubmitAsync(page, ("Input.OldPassword", "wrong"),
            ("Input.NewPassword", NewPassword), ("Input.ConfirmPassword", NewPassword));
        Assert.Contains("Incorrect password", wrong.Document.QuerySelector(".problem")!.TextContent);
        Assert.Contains("changed", (await SaveAsync("/ChangePassword", "form", ("Input.OldPassword", IdentityApp.Password),
            ("Input.NewPassword", NewPassword), ("Input.ConfirmPassword", NewPassword))).Message);
        Assert.Equal("/", (await app.OpenBrowser().SignInAsync(email, NewPassword)).Location);

        async Task<PageResponse> SaveAsync(string path, string selector, params (string Name, string? Value)[] values) =>
            await browser.GetAsync((await browser.SubmitFormAsync(
                await browser.GetAsync($"{Account}/Manage{path}"), selector, values)).Location!);
    }

    [Fact]
    public async Task Two_factor_can_be_managed()
    {
        var (browser, email) = await SignInAsync();
        var setup = await browser.GetAsync($"{Account}/Manage/EnableAuthenticator");
        Assert.StartsWith("otpauth://totp/Lunair:", LinkIn(setup, "a[href^=otpauth]"));
        Assert.NotNull((await browser.SubmitFormAsync(setup, "#send-code", ("Input.Code", "000000x")))
            .Document.QuerySelector("#Input_Code-problem"));

        await app.EnableTwoFactorAsync(email);
        browser = app.OpenBrowser();
        var (key, _) = await app.EnableTwoFactorAsync(email);
        var codePage = await browser.GetAsync((await browser.SignInAsync(email)).Location!);
        await browser.SubmitAsync(codePage, ("Code", TwoFactorTests.CreateCode(key)));
        AssertLook(await browser.GetAsync($"{Account}/Manage/TwoFactorAuthentication"));

        var generate = await browser.GetAsync($"{Account}/Manage/GenerateRecoveryCodes");
        AssertLook(generate);
        var codes = await browser.GetAsync((await browser.SubmitAsync(generate)).Location!);
        Assert.Equal(10, codes.Document.QuerySelectorAll("code.recovery-code").Length);

        var disable = await browser.GetAsync($"{Account}/Manage/Disable2fa");
        AssertLook(disable);
        await browser.SubmitAsync(disable);
        Assert.False(await app.WithUsersAsync(async users => (await users.FindByEmailAsync(email))!.TwoFactorEnabled));
    }

    [Fact]
    public async Task Data_can_be_downloaded_and_the_account_deleted()
    {
        var (browser, email) = await SignInAsync();

        var download = await browser.SubmitAsync(await browser.GetAsync($"{Account}/Manage/PersonalData"));
        Assert.Contains(email, download.Body);

        var delete = await browser.GetAsync($"{Account}/Manage/DeletePersonalData");
        Assert.Contains("Incorrect password", (await browser.SubmitAsync(delete, ("Input.Password", "wrong"))).Document.QuerySelector(".problem")!.TextContent);
        await browser.SubmitAsync(delete, ("Input.Password", IdentityApp.Password));
        Assert.Null(await app.WithUsersAsync(users => users.FindByEmailAsync(email)));
    }

    [Fact]
    public async Task Only_administrators_see_links_to_the_admin_area()
    {
        var (user, _) = await SignInAsync();
        var (administrator, _, _) = await app.SignInAdministratorAsync();

        foreach (var path in new[] { "/", $"{Account}/Manage" })
        {
            Assert.Null((await user.GetAsync(path)).Document.QuerySelector("a[href='/Admin']"));
            Assert.NotNull((await administrator.GetAsync(path)).Document.QuerySelector("a[href='/Admin']"));
        }
    }

    private async Task<(Browser Browser, string Email)> SignInAsync()
    {
        var email = await app.CreateUserAsync();
        var browser = app.OpenBrowser();
        await browser.SignInAsync(email);
        return (browser, email);
    }

    private static string LinkIn(PageResponse page, string selector) => page.Document.QuerySelector(selector)!.GetAttribute("href")!;

    private static void AssertLook(PageResponse page)
    {
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.EndsWith(" - Lunair", page.Document.Title);
        Assert.Single(page.Document.QuerySelectorAll("link[rel=stylesheet]"));
        Assert.NotNull(page.Document.QuerySelector(".brand"));
        Assert.DoesNotContain("bootstrap", page.Body);
        Assert.DoesNotContain("jquery", page.Body);
    }
}
